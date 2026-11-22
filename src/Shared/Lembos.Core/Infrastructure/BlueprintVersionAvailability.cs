namespace Lembos.Core.Infrastructure;

public enum BlueprintVersionAvailability
{
    Unknown = 0,
    Available = 1,
    Unauthorized = 2,
    NotFound = 3,
    Unreachable = 4,
    DigestMismatch = 5,
    Error = 6
}
