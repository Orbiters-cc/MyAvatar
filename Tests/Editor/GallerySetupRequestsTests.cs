using System;
using NUnit.Framework;
using Orbiters.MyAvatar.Editor.Gallery;
using UnityEditor;

namespace Orbiters.MyAvatar.Editor.Tests
{
    // Orbiters - N4N0's setup requests read their state from My Avatar (Toolkit's ProjectSetupRequests asks on the editor tick
    // after the start): a request whose gallery lookup is still under way is no failure, and one with nothing to do is done.
    public class GallerySetupRequestsTests
    {
        private const string Pending = "Orbiters.MyAvatar.SetupRequest.";

        [Test]
        public void ARequestWithNoJobYetIsNeverTakenForALostOne()
        {
            // Unity gives "" for a key never set, whatever default is asked (measured, 2022.3.22f1).
            string token = "request-" + Guid.NewGuid().ToString("N");
            Assert.AreEqual("", SessionState.GetString(Pending + token, null), "Unity's own behaviour, the case this covers");
            var (state, message, _) = new GallerySetupRequests().Status(token);
            Assert.AreEqual("failed", state, "no start in this session: Unity reloaded before it began");
            StringAssert.Contains("reloaded", message);
            StringAssert.DoesNotContain("lost track", message);
        }

        [Test]
        public void ARequestForTheVersionTheAvatarHasIsDoneAtOnce()
        {
            string token = "request-" + Guid.NewGuid().ToString("N");
            SessionState.SetString(Pending + token, "done:N4N0 1.0.25|1.0.25");
            try
            {
                var (state, message, version) = new GallerySetupRequests().Status(token);
                Assert.AreEqual(("done", "N4N0 1.0.25", "1.0.25"), (state, message, version));
            }
            finally { SessionState.EraseString(Pending + token); }
        }
    }
}
