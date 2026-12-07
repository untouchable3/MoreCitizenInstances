using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using ColossalFramework.IO;
using ColossalFramework.Packaging;
using ICSharpCode.SharpZipLib.Zip;

namespace MoreCitizenInstances
{
    internal sealed class LatestSaveAttachment
    {
        private readonly string path;
        private readonly long length;
        private readonly DateTime modifiedUtc;
        private readonly DateTime createdUtc;
        internal readonly string UnavailableReason;

        private LatestSaveAttachment(string reason) { UnavailableReason = reason; }

        private LatestSaveAttachment(FileInfo file)
        {
            path = file.FullName;
            length = file.Length;
            modifiedUtc = file.LastWriteTimeUtc;
            createdUtc = file.CreationTimeUtc;
        }

        internal string Preview
        {
            get
            {
                if (UnavailableReason != null) return UnavailableReason;
                return Path.GetFileName(path) + "　" + modifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
                    + "　" + (length / 1048576d).ToString("0.##", CultureInfo.CurrentCulture) + " MiB";
            }
        }

        internal static LatestSaveAttachment Capture()
        {
            try
            {
                var paths = new List<string>();
                foreach (Package.Asset asset in PackageManager.FilterAssets(new[] { UserAssetType.SaveGameMetaData }))
                {
                    if (asset == null || asset.package == null) continue;
                    string candidate = asset.package.packagePath;
                    if (!String.IsNullOrEmpty(candidate) && !PackageManager.IsCloudPath(candidate))
                        paths.Add(candidate);
                }
                return Select(DataLocation.saveLocation, paths);
            }
            catch (Exception ex) { return new LatestSaveAttachment(ModLanguage.Text("读取本地存档列表失败 · ", "Could not read the local save list · ") + ex.Message); }
        }

        internal static LatestSaveAttachment Select(string directory, IEnumerable<string> paths)
        {
            string root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            FileInfo newest = null;
            foreach (string candidate in paths)
            {
                FileInfo file = new FileInfo(candidate);
                if (!file.FullName.StartsWith(root, StringComparison.OrdinalIgnoreCase) ||
                    !String.Equals(file.Extension, ".crp", StringComparison.OrdinalIgnoreCase) || !file.Exists) continue;
                if (newest == null || file.LastWriteTimeUtc > newest.LastWriteTimeUtc ||
                    (file.LastWriteTimeUtc == newest.LastWriteTimeUtc && String.CompareOrdinal(file.FullName, newest.FullName) < 0))
                    newest = file;
            }
            return newest == null ? new LatestSaveAttachment(ModLanguage.Text("找不到游戏已识别的本地存档。", "No local save recognized by the game was found.")) : new LatestSaveAttachment(newest);
        }

        internal void WriteTo(ZipOutputStream zip)
        {
            // Deny writes and replacement while streaming the previewed version.
            using (var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Verify(source);
                zip.PutNextEntry(new ZipEntry("save/latest.crp") { Size = length, IsUnicodeText = true });
                byte[] buffer = new byte[65536];
                int count;
                while ((count = source.Read(buffer, 0, buffer.Length)) != 0)
                    zip.Write(buffer, 0, count);
                Verify(source);
                zip.CloseEntry();
            }
        }

        private void Verify(FileStream source)
        {
            if (length == 0 || source.Length != length || File.GetLastWriteTimeUtc(path) != modifiedUtc ||
                File.GetCreationTimeUtc(path) != createdUtc)
                throw new IOException(ModLanguage.Text("存档为空或已在预览后更改，请重新勾选以更新预览。", "The save is empty or changed after preview. Select the checkbox again to refresh it."));
        }
    }
}
