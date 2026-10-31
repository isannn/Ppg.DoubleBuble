namespace DoubleBuble.Core.Actions;

/// <summary>Physical-delete seam: tests inject a fake so the real
/// Recycle Bin is never touched outside production runs.</summary>
internal interface IFileDeleter
{
    void DeleteToRecycleBin(string path);
}

/// <summary>Windows shell delete — the file lands in the Recycle Bin.
/// Throws (IOException and friends) when the shell can't recycle the
/// path: network/UNC, bin-disabled volume, oversized file.</summary>
internal sealed class RecycleBinFileDeleter : IFileDeleter
{
    public void DeleteToRecycleBin(string path)
    {
        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
            path,
            Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
            Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
    }
}
