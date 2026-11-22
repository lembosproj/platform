namespace Lembos.Orchestrator.Infrastructure.Persistence.Seeding;

/// <summary>What a sample component declares it needs to run, derived rather than declared per component.</summary>
/// <remarks>
/// Almost every field of a spec follows from the component's blueprint and the resources it depends on, so writing each
/// by hand would risk a spec that contradicts its catalog entry. This is sample shaping, not a platform rule: nothing
/// in the domain derives a spec from a blueprint.
/// </remarks>
internal static class InstanceSpecShapes
{
    /// <summary>
    /// What a component built from each blueprint supplies for the inputs its blueprint leaves to the spec.
    /// </summary>
    /// <remarks>
    /// Keyed by the blueprint's own input names, so a chart that takes no replica count is given none. Ports come from
    /// the blueprint, because only the web-service chart renders an ingress.
    /// </remarks>
    public static IReadOnlyList<(string Name, string Json)> For(
        string blueprint) =>
        blueprint switch
        {
            "platform/helm-web-service" =>
                [
                    ("replicas", "2"),
                    // Metrics is never public, and separate from the serving port on purpose: an
                    // operator scraping metrics and the internet reaching the service are different
                    // audiences, and one port serving both is how a metrics endpoint ends up on the
                    // open internet.
                    ("ports", """
                               [{"name":"http","port":8080,"protocol":"http","isPublic":true},
                                {"name":"metrics","port":9090,"protocol":"http","isPublic":false}]
                               """)
                ],

            // Takes its work from a queue, so it has somewhere to be reached *from* and nothing to
            // expose.
            "platform/helm-worker" =>
                [
                    ("replicas", "2"),
                    ("ports", """[{"name":"metrics","port":9090,"protocol":"http","isPublic":false}]""")
                ],

            _ => []
        };
}
