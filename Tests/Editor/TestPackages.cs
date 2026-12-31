using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using UnityEditor;

namespace Orbiters.MyAvatar.Editor.Tests
{
    // A .unitypackage of project files, the same on every computer: on a Mac, Unity's own export writes the files' system
    // attributes into the archive, as records the package reader refuses.
    internal static class TestPackages
    {
        /// <param name="unknown">One of the files goes in under a GUID this project never had.</param>
        internal static void Export(string[] paths, string package, string unknown = null)
        {
            using (var archive = new GZipStream(File.Create(package), CompressionLevel.Fastest))
            {
                foreach (string path in paths)
                {
                    string own = AssetDatabase.AssetPathToGUID(path), guid = path == unknown ? System.Guid.NewGuid().ToString("N") : own;
                    Record(archive, guid + "/asset", File.ReadAllBytes(path));
                    Record(archive, guid + "/asset.meta", Encoding.UTF8.GetBytes(File.ReadAllText(path + ".meta").Replace(own, guid)));
                    Record(archive, guid + "/pathname", Encoding.UTF8.GetBytes(path));
                }
                archive.Write(new byte[1024], 0, 1024);
            }
        }

        private static void Record(Stream archive, string name, byte[] content)
        {
            var header = new byte[512];
            void Put(int at, string text) => Encoding.ASCII.GetBytes(text, 0, text.Length, header, at);
            Put(0, name); Put(100, "0000644\0"); Put(108, "0000000\0"); Put(116, "0000000\0");
            Put(124, Convert.ToString(content.Length, 8).PadLeft(11, '0') + "\0"); Put(136, "00000000000\0");
            Put(148, "        "); Put(156, "0"); Put(257, "ustar\0" + "00");
            int sum = 0;
            foreach (byte b in header) sum += b;
            Put(148, Convert.ToString(sum, 8).PadLeft(6, '0') + "\0 ");
            archive.Write(header, 0, 512);
            archive.Write(content, 0, content.Length);
            archive.Write(new byte[(512 - content.Length % 512) % 512], 0, (512 - content.Length % 512) % 512);
        }
    }
}
