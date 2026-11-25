namespace Lembos.AppHost.Extensions;

internal static class EmulatorReferences
{
    extension<T>(IResourceBuilder<T> service) where T : IResourceWithEnvironment, IResourceWithWaitSupport
    {
        /// <summary>
        /// Waits for the emulators this run has, and refers to the AWS one. Either may be missing: the host runs only
        /// the one the sample is seeded in.
        /// </summary>
        public IResourceBuilder<T> WithEmulators(
            IResourceBuilder<FlociAwsContainerResource>? aws,
            IResourceBuilder<FlociAzureContainerResource>? azure)
        {
            if (aws is not null)
                service.WithReference(aws).WaitFor(aws);

            if (azure is not null)
                service.WaitFor(azure);

            return service;
        }
    }
}
