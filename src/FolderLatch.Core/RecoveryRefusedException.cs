namespace FolderLatch.Core;

/// <summary>The elevated helper refused its input (<see cref="OwnershipRepair"/>): nothing was changed.</summary>
public sealed class RecoveryRefusedException : Exception
{
    public RecoveryRefusedException()
    {
    }

    public RecoveryRefusedException(string message)
        : base(message)
    {
    }

    public RecoveryRefusedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
