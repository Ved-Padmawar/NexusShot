using System.Runtime.InteropServices;
using NexusShot.Core;

namespace NexusShot.Platform;

/// <summary>The system Save dialog, for Save As.</summary>
public static class FilePicker
{
    private const uint FOS_OVERWRITEPROMPT = 0x00000002;

    private static readonly Guid CLSID_FileSaveDialog = new("C0B4E2F3-BA21-4773-8DBA-335EC946EB8B");

    /// <summary>The chosen path, or null if the user cancelled. <paramref name="formats"/> are the
    /// types offered, the first preselected; the path's extension names the one picked.</summary>
    public static string? SaveImage(nint owner, string suggestedName, string? initialFolder,
        IReadOnlyList<ImageFormat> formats)
    {
        var size = Marshal.SizeOf<COMDLG_FILTERSPEC>();
        var buffer = Marshal.AllocHGlobal(size * formats.Count);
        try
        {
            for (var i = 0; i < formats.Count; i++)
                Marshal.StructureToPtr(Filter(formats[i]), buffer + i * size, false);

            return FileDialog.Show(CLSID_FileSaveDialog, FOS_OVERWRITEPROMPT, owner, initialFolder, dialog =>
            {
                dialog.SetFileTypes((uint)formats.Count, buffer);
                // Without it the dialog would not append the picked type's extension to a bare name.
                dialog.SetDefaultExtension(ImageFiles.ExtensionOf(formats[0])[1..]);
                dialog.SetFileName(suggestedName);
            });
        }
        finally
        {
            for (var i = 0; i < formats.Count; i++)
                Marshal.DestroyStructure<COMDLG_FILTERSPEC>(buffer + i * size);
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static COMDLG_FILTERSPEC Filter(ImageFormat format) => format switch
    {
        ImageFormat.Jpeg => new() { pszName = "JPEG image", pszSpec = "*.jpg;*.jpeg" },
        ImageFormat.Bmp => new() { pszName = "BMP image", pszSpec = "*.bmp" },
        _ => new() { pszName = "PNG image", pszSpec = "*.png" },
    };

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct COMDLG_FILTERSPEC
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string pszName;
        [MarshalAs(UnmanagedType.LPWStr)] public string pszSpec;
    }
}
