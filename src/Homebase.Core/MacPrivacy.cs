namespace Homebase.Core;

/// <summary>
/// macOS keeps some places, drives that can be unplugged among them, from any program it hasn't been told may use them,
/// whoever that program runs as and whatever a folder's permissions say. A background service can't be asked about: somebody
/// has to turn it on under Full Disk Access.
/// </summary>
public static class MacPrivacy
{
    /// <summary>What the service is called in that list.</summary>
    public const string Service = "Homebase.Server";

    // EPERM can come from privacy controls or other macOS restrictions, such as a locked folder.
    private const int NotPermitted = 1;

    /// <summary>Whether macOS reported "Operation not permitted". The error doesn't identify the cause.</summary>
    public static bool OperationNotPermitted(Exception error) =>
        OperatingSystem.IsMacOS() && error is UnauthorizedAccessException { InnerException: IOException { HResult: NotPermitted } };
}
