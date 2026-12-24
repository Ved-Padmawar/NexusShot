namespace NexusShot.Platform;

/// <summary>The system folder picker.</summary>
public static class FolderPicker
{
    private const uint FOS_PICKFOLDERS = 0x00000020;

    private static readonly Guid CLSID_FileOpenDialog = new("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7");

    /// <summary>The chosen folder, or null if the user cancelled.</summary>
    public static string? Pick(nint owner, string? initial) =>
        FileDialog.Show(CLSID_FileOpenDialog, FOS_PICKFOLDERS, owner, initial);
}
