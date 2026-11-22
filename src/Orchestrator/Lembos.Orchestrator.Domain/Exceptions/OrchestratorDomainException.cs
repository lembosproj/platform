namespace Lembos.Orchestrator.Domain.Exceptions;

public class OrchestratorDomainException : Exception
{
    public OrchestratorDomainException() { }

    public OrchestratorDomainException(string message) : base(message) { }

    public OrchestratorDomainException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
