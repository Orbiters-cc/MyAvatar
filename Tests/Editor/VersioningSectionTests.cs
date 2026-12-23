#if MYAVATAR_UNITGIT
using System.Linq;
using NUnit.Framework;
using Orbiters.UnitGit.Editor;
using UnityEngine.UIElements;

namespace Orbiters.MyAvatar.Editor.Tests
{
    public sealed class VersioningSectionTests
    {
        // "Git is not installed" was said twice, the second time as a warning of ours that was reported.
        [Test]
        public void WithoutGitOnlyItsCardSaysSo()
        {
            var section = new VersioningSection();
            section.Show(new UnitGitSummary { GitAvailable = false, Error = "Git is not installed." });
            var shown = section.Query<Label>().ToList().Where(l => (l.text ?? "").Contains("Git is not installed") && l.resolvedStyle.display != DisplayStyle.None).ToList();
            Assert.AreEqual(1, shown.Count);
            Assert.IsTrue(shown[0].ClassListContains("git-setup__text"));
            Assert.IsNotNull(section.Query<Button>().ToList().FirstOrDefault(b => b.text == "Get Git"));

            section.Show(new UnitGitSummary { GitAvailable = true, Error = "The history could not be read." });
            Assert.IsNotNull(section.Query<Label>().ToList().FirstOrDefault(l => l.text == "The history could not be read."), "Any other problem is still said");
        }
    }
}
#endif
