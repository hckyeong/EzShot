namespace EzShot.Infrastructure.Recording;

public interface IRecordingProcessRunner
{
    Task RunAsync(string arguments, CancellationToken cancellationToken);
}
