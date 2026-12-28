using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using NUnit.Framework;

namespace Glitchr.Store.Tests
{
    /// <summary>
    /// The Asset Store Publishing Tools' update, in its pure parts: the Asset Store's answer about
    /// the newest version, the update the Installed tab offers on the tools' row, the version read
    /// inside the copy the Asset Store downloaded.
    /// </summary>
    public class PublishingToolsTests
    {
        private const string Answer = @"{
   ""version"" : ""12.0.6"",
   ""name"" : ""Asset Store | Publishing Tools"",
   ""category"" : ""Editor Extensions/Utilities"",
   ""id"" : ""115"",
   ""publisher"" : ""Unity Technologies""
}";

        private string directory;

        [SetUp]
        public void SetUp()
        {
            directory = Path.Combine(Path.GetTempPath(), "forge-store-tools-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
        }

        [TearDown]
        public void TearDown() => Directory.Delete(directory, true);

        [Test]
        public void TheAssetStoresAnswerGivesTheNewestVersion()
        {
            Assert.AreEqual("12.0.6", PublishingTools.VersionIn(Answer));
            Assert.IsNull(PublishingTools.VersionIn(@"{""name"": ""no version""}"));
            Assert.IsNull(PublishingTools.VersionIn("<html>not JSON</html>"));
            Assert.IsNull(PublishingTools.VersionIn(string.Empty));
            Assert.IsNull(PublishingTools.VersionIn(null));
        }

        [Test]
        public void TheToolsRowOffersTheNewestVersionWhenTheProjectsIsOlder()
        {
            // As the Asset Store's copy sits in a project: a folder of Packages/, not in the manifest.
            const string manifest = @"{""dependencies"": {""com.example.tool"": ""1.0.0""}}";
            const string locked = @"{""dependencies"": {
  ""com.unity.asset-store-tools"": {""version"": ""file:com.unity.asset-store-tools"", ""depth"": 0, ""source"": ""embedded"", ""dependencies"": {}},
  ""com.example.tool"": {""version"": ""1.0.0"", ""depth"": 0, ""source"": ""registry"", ""dependencies"": {}, ""url"": ""https://upm.example.com""}
}}";
            var resolved = new Dictionary<string, string> { [PublishingTools.Package] = "12.0.5", ["com.example.tool"] = "1.0.0" };
            Dictionary<string, InstalledPackage> packages = InstalledPackages.Read(manifest, locked, resolved).ToDictionary(p => p.Name);
            InstalledPackage tools = packages[PublishingTools.Package];

            PackageUpdate update = PublishingTools.UpdateFor(tools, "12.0.6");
            Assert.IsNotNull(update, "embedded and out of the manifest, the tools still have their update");
            Assert.AreEqual(PublishingTools.Package, update.Name);
            Assert.AreEqual("12.0.6", update.ToVersion);

            Assert.IsNull(PublishingTools.UpdateFor(tools, "12.0.5"), "the same version is no update");
            Assert.IsNull(PublishingTools.UpdateFor(tools, "12.0.4"), "never back");
            Assert.IsNull(PublishingTools.UpdateFor(tools, null), "the Asset Store did not answer");
            Assert.IsNull(PublishingTools.UpdateFor(packages["com.example.tool"], "12.0.6"), "the tools' update is the tools' only");
            Assert.IsNull(PublishingTools.UpdateFor(null, "12.0.6"));

            // Not resolved by Unity yet: no version to compare, no update offered.
            InstalledPackage unknown = InstalledPackages.Read(manifest, locked).First(p => p.Name == PublishingTools.Package);
            Assert.IsNull(PublishingTools.UpdateFor(unknown, "12.0.6"));

            // From Unity's repository by its Git URL (12.0.0, its last release there): the same update.
            var git = new InstalledPackage { Name = PublishingTools.Package, Requested = "https://github.com/Unity-Technologies/com.unity.asset-store-tools.git", Source = InstalledPackage.Git, Version = "12.0.0" };
            Assert.AreEqual("12.0.6", PublishingTools.UpdateFor(git, "12.0.6")?.ToVersion);
        }

        [Test]
        public void TheVersionIsReadInsideTheDownloadedCopy()
        {
            string file = Path.Combine(directory, "Asset Store Publishing Tools.unitypackage");
            WritePackage(file,
                ("0a1b2c3d4e5f60718293a4b5c6d7e8f9", "Packages/com.unity.asset-store-tools/Editor/Big.cs", new string('x', 100000)),
                ("11111111111111111111111111111111", "Packages/com.example.other/package.json", @"{""name"": ""com.example.other"", ""version"": ""9.9.9""}"),
                ("22222222222222222222222222222222", "Packages/com.unity.asset-store-tools/package.json", "\uFEFF{\n  \"name\": \"com.unity.asset-store-tools\",\n  \"version\": \"12.0.6\"\n}"),
                ("33333333333333333333333333333333", "Packages/com.unity.asset-store-tools/CHANGELOG.md", "# Changelog"));

            Assert.AreEqual("12.0.6", PublishingTools.VersionInside(file));
        }

        [Test]
        public void AFileThatIsNotTheToolsHasNoVersion()
        {
            string other = Path.Combine(directory, "other.unitypackage");
            WritePackage(other, ("11111111111111111111111111111111", "Assets/Example/package.json", @"{""version"": ""1.0.0""}"));
            Assert.IsNull(PublishingTools.VersionInside(other), "another package's package.json is not the tools'");

            string text = Path.Combine(directory, "text.unitypackage");
            File.WriteAllText(text, "not a gzipped tar");
            Assert.IsNull(PublishingTools.VersionInside(text));

            Assert.IsNull(PublishingTools.VersionInside(Path.Combine(directory, "missing.unitypackage")));
        }

        /// <summary>A .unitypackage as Unity writes it: a gzipped tar of (guid)/asset, (guid)/asset.meta and (guid)/pathname.</summary>
        private static void WritePackage(string file, params (string Guid, string Path, string Content)[] assets)
        {
            using (FileStream stream = File.Create(file))
            using (var gzip = new GZipStream(stream, CompressionMode.Compress))
            {
                foreach ((string guid, string path, string content) in assets)
                {
                    WriteEntry(gzip, "./" + guid + "/asset", Encoding.UTF8.GetBytes(content));
                    WriteEntry(gzip, "./" + guid + "/asset.meta", Encoding.UTF8.GetBytes("fileFormatVersion: 2\nguid: " + guid + "\n"));
                    WriteEntry(gzip, "./" + guid + "/pathname", Encoding.UTF8.GetBytes(path + "\n00"));
                }
                gzip.Write(new byte[1024], 0, 1024); // a tar ends with two empty blocks
            }
        }

        private static void WriteEntry(Stream tar, string name, byte[] content)
        {
            var header = new byte[512];
            Encoding.ASCII.GetBytes(name).CopyTo(header, 0);
            Encoding.ASCII.GetBytes("0000644\0").CopyTo(header, 100);
            Encoding.ASCII.GetBytes(Convert.ToString(content.Length, 8).PadLeft(11, '0') + "\0").CopyTo(header, 124);
            header[156] = (byte)'0';
            tar.Write(header, 0, 512);
            tar.Write(content, 0, content.Length);
            int padding = (512 - content.Length % 512) % 512;
            tar.Write(new byte[padding], 0, padding);
        }
    }
}
