using System.Globalization;
using Aspire.Hosting.Dotnet;
using Lembos.AppHost.Extensions;

namespace Lembos.AppHost.Platform;

/// <summary>The development gateway, and the origins it publishes.</summary>
/// <remarks>
/// An OpenID Connect issuer, a redirect URI and a CORS origin are values that a browser and several servers must
/// agree on <em>as strings</em>. Behind the gateway they are constants of the platform contract, as they are behind
/// an ingress, so the app host produces the same settings that a chart must produce.
/// </remarks>
internal sealed class PlatformGateway
{
    private readonly GatewaySection _config;

    /// <summary>The proxy, or null when the gateway is switched off.</summary>
    private readonly IResourceBuilder<DotnetProjectResource>? _proxy;

    private PlatformGateway(GatewaySection config, IResourceBuilder<DotnetProjectResource>? proxy)
    {
        _config = config;
        _proxy = proxy;
    }

    internal bool Enabled => _proxy is not null;

    /// <summary>Declares the proxy, bound to the two ports the platform is reached on.</summary>
    /// <remarks>
    /// Declared before the services it fronts, so that <see cref="PublicOrigin"/> can give a URL while those
    /// services are being declared. Identity needs its issuer at the moment it is declared.
    /// </remarks>
    internal static PlatformGateway Add(IDistributedApplicationBuilder builder, GatewaySection config)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(config);

        if (!config.Enabled)
            return new PlatformGateway(config, proxy: null);

        var proxy = builder.AddDotnetProject("gateway", new Projects.Lembos_AppHost_Proxy().ProjectPath)
            .WithDisplayOrder(0)
            .WithTags("aspire")
            .WithIconName("Router", IconVariant.Regular)
            .WithEndpoint("http", endpoint => Bind(endpoint, "http", config.HttpPort))
            .WithEndpoint("https", endpoint => Bind(endpoint, "https", config.HttpsPort))
            // Only so the index page can spell the URLs it lists. The routing table itself arrives one
            // service at a time, from Publish.
            .WithAppSettings(settings => settings.AddSection("Gateway", gateway =>
                gateway.Add("HttpsPort", config.HttpsPort.ToString(CultureInfo.InvariantCulture))))
            .WithUrls(context =>
            {
                // Its own address, and only its own.
                //
                // It used to list every published hostname here, which duplicated what each resource already
                // shows next to itself and grew a line every time something new was published. This address
                // is not the dead end that reading suggests: every *proxied* route matches on Host, so
                // nothing routes here — but the index page does, and it lists exactly those hostnames,
                // generated from the routing table rather than from a second pass over the same map.
                //
                // So the one link on the gateway is the one page that answers the question the gateway is
                // opened to ask.
                context.Urls.Clear();

                context.Urls.Add(new ResourceUrlAnnotation
                {
                    Url = string.Create(CultureInfo.InvariantCulture, $"https://localhost:{config.HttpsPort}"),
                    DisplayText = "gateway"
                });
            });

        return new PlatformGateway(config, proxy);
    }

    /// <summary>Gives a service a hostname, and the gateway a route to it.</summary>
    /// <remarks>
    /// The destination is <c>http://{component}</c>, a service name rather than an address. The proxy resolves it
    /// through service discovery, so the services behind it can take a new port on every run while the hostname in
    /// front of them stays the same.
    /// </remarks>
    internal void Publish(string component, IResourceBuilder<DotnetProjectResource> service)
    {
        ArgumentNullException.ThrowIfNull(service);

        if (_proxy is null || _config.HostName(component) is not { } host)
            return;

        _proxy
            // The reference is what makes "http://identity" resolvable here; the wait is what stops the
            // gateway answering on a hostname whose service has not finished migrating.
            .WithReference(service)
            .WaitFor(service);

        Route(component, host, destination => destination.Add("Address", $"http://{component}"));

        service.WithUrls(context =>
        {
            // The endpoint the host allocated still works; it is simply not the address anything should be
            // told about, because it is a different address every run. Withdrawn rather than left alongside,
            // so the dashboard offers one link per service and it is the one the issuer, the redirect URIs
            // and the CORS policy were all written against.
            //
            // Only the two a launch profile contributes. A service that declared an endpoint deliberately — an
            // internal listener — meant it, and it has no public hostname to be reached by instead, so removing its
            // link would leave no way to open it at all.
            foreach (var url in context.Urls
                         .Where(url => url.Endpoint?.EndpointName is "http" or "https")
                         .ToList())
            {
                context.Urls.Remove(url);
            }

            if (_config.PublicOrigin(component) is { } origin)
                context.Urls.Add(new ResourceUrlAnnotation { Url = origin, DisplayText = component });
        });
    }

    /// <summary>Gives one <em>endpoint</em> a hostname, and the gateway a route to it.</summary>
    /// <remarks>
    /// For the two cases <see cref="Publish"/> cannot handle: a resource that is not a project, and a project
    /// endpoint that service discovery would not pick. Service discovery resolves a <em>resource</em>, so it cannot
    /// reach a container, which publishes no discovery variables, or choose between two endpoints of one service. An
    /// <see cref="EndpointReference"/> names one listener and the host resolves it at run time, so the resource can
    /// still take a new port on every run.
    /// </remarks>
    /// <param name="component">The published name, which is a key in <see cref="GatewaySection.Hosts"/>.</param>
    /// <param name="resource">What is being published. Need not be a project.</param>
    /// <param name="waitForIt">
    /// False for the one resource that must wait for the gateway instead: Temporal's web UI, which reads Identity's
    /// discovery document through it as it starts. Waiting both ways would be a cycle.
    /// </param>
    /// <param name="keepsHost">
    /// True for a resource that checks a WebSocket's origin against the Host it was sent to: webhook-tester, whose
    /// session page refuses its live feed when the two differ and starts a new session instead. Otherwise the proxy
    /// forwards the destination's host, which is what a service behind forwarded headers expects.
    /// </param>
    internal void PublishEndpoint<T>(
        string component, IResourceBuilder<T> resource, string endpointName, bool waitForIt = true, bool keepsHost = false)
        where T : class, IResourceWithEndpoints
    {
        ArgumentNullException.ThrowIfNull(resource);

        if (_proxy is null || _config.HostName(component) is not { } host)
            return;

        // Run mode only, and this is the one publish path where that has to be said out loud.
        //
        // A service route survives publishing because its destination is a service name every deployment
        // resolves. These destinations are endpoints of particular resources, and the resources are
        // development infrastructure — a mail catcher, a webhook catcher, two consoles. Floci's console is not even in a published app model, so the route emitted for it
        // named a resource the manifest does not contain: a reference nothing could resolve, in the document
        // that is supposed to describe a deployment.
        //
        // What an ingress publishes is a chart's decision. This one is the development gateway's.
        if (!_proxy.ApplicationBuilder.ExecutionContext.IsRunMode)
            return;

        // Checked rather than trusted. GetEndpoint returns a reference for a name that does not exist and
        // fails later, while resolving it — by which point the message is about an unresolved reference
        // rather than about the endpoint nobody declared. The names a container's integration gives its
        // listeners are not something this file can see, so getting one wrong is easy and finding out is not.
        var declared = resource.Resource.Annotations.OfType<EndpointAnnotation>().Select(e => e.Name).ToList();

        if (declared.Count > 0 && !declared.Contains(endpointName, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"'{resource.Resource.Name}' has no endpoint named '{endpointName}', so publishing it as "
                + $"'{component}' would route to nothing. It declares: {string.Join(", ", declared)}.");
        }

        var endpoint = resource.GetEndpoint(endpointName);

        // No WithReference: nothing here is resolved by name. The wait is kept for the reason the other
        // publish keeps it — a hostname that answers before the thing behind it is listening produces a
        // connection error where "still starting" is the true answer.
        if (waitForIt)
            _proxy.WaitFor(resource);

        Route(component, host, destination => destination.Add("Address", endpoint), keepsHost);

        resource.WithUrls(context =>
        {
            // The endpoint's own link, withdrawn in favour of the hostname now in front of it.
            foreach (var url in context.Urls
                         .Where(url => url.Endpoint?.EndpointName == endpointName)
                         .ToList())
            {
                context.Urls.Remove(url);
            }

            if (_config.PublicOrigin(component) is { } origin)
                context.Urls.Add(new ResourceUrlAnnotation { Url = origin, DisplayText = component });
        });
    }

    /// <summary>One hostname, and the cluster it forwards to.</summary>
    /// <remarks>
    /// Shared by both publish paths, so neither can write the route differently. A route that matched less than the
    /// whole hostname would break query strings, WebSocket upgrades or sub-paths.
    /// </remarks>
    private void Route(
        string component, string host, Action<ResourceBuilder.AppSettingsBuilder> address, bool keepsHost = false) =>
        _proxy!.WithAppSettings(settings => settings.AddSection("ReverseProxy", proxy =>
        {
            proxy.AddSection("Routes", routes => routes.AddSection(component, route =>
            {
                route.Add("ClusterId", component);

                if (keepsHost)
                {
                    route.AddSection("Transforms", transforms =>
                        transforms.AddSection("0", transform => transform.Add("RequestHeaderOriginalHost", "true")));
                }

                route.AddSection("Match", match =>
                {
                    match.Add("Hosts", [host]);
                    // Everything under the hostname, including the paths that carry a query string and the
                    // ones that upgrade to a WebSocket — which is what the Portal's circuit is.
                    match.Add("Path", "{**catch-all}");
                });
            }));

            proxy.AddSection("Clusters", clusters => clusters.AddSection(component, cluster =>
                cluster.AddSection("Destinations", destinations =>
                    destinations.AddSection("service", address))));
        }));

    /// <summary>The origin one component should address another by.</summary>
    /// <remarks>
    /// A literal when the gateway is on and the target is published, and the target's own endpoint otherwise. Both
    /// are a <see cref="ReferenceExpression"/>, so a caller builds a list of allowed origins the same way from
    /// constants or from endpoints the host has not allocated yet.
    /// </remarks>
    internal ReferenceExpression OriginOf(string component, IResourceBuilder<DotnetProjectResource> service)
    {
        ArgumentNullException.ThrowIfNull(service);

        // The proxy first, not just the hostname. A switched-off gateway leaves the contract's hosts map
        // exactly where it was — it is a list of names, not a list of running routes — so reading the origin
        // out of it without checking would hand every service an address nothing is listening on, which is
        // precisely the failure switching the gateway off is meant to avoid.
        return _proxy is not null && _config.PublicOrigin(component) is { } origin
            ? ReferenceExpression.Create($"{origin}")
            : ReferenceExpression.Create($"{service.GetEndpoint("https")}");
    }

    /// <summary>
    /// The origin a published component is reached at, or null when the gateway is off or it is not published.
    /// </summary>
    internal string? PublicOrigin(string component) => _proxy is null ? null : _config.PublicOrigin(component);

    /// <summary>
    /// The hostname a published component answers on, or null when the gateway is off or it is not published.
    /// </summary>
    internal string? HostName(string component) => _proxy is null ? null : _config.HostName(component);

    /// <summary>Holds a resource back until the gateway is serving.</summary>
    internal void IsWaitedForBy<T>(IResourceBuilder<T> resource) where T : IResourceWithWaitSupport
    {
        if (_proxy is not null)
            resource.WaitFor(_proxy);
    }

    private static void Bind(EndpointAnnotation endpoint, string scheme, int port)
    {
        endpoint.UriScheme = scheme;
        endpoint.Port = port;

        // Unproxied, so the port a browser is sent to is the port the process binds. The host's forwarder
        // would work, and would sit between a TLS handshake and the certificate that has to satisfy it for a
        // hostname neither of them chose — a layer with nothing to contribute and one more way to be wrong.
        endpoint.TargetPort = port;
        endpoint.IsProxied = false;
        endpoint.IsExternal = true;
    }
}
