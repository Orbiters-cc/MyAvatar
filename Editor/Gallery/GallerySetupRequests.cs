using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Orbiters.Toolkit.Editor;
using Orbiters.Toolkit.Editor.VRChat;
using UnityEditor;
using UnityEngine;

namespace Orbiters.MyAvatar.Editor.Gallery
{
    /// <summary>
    /// My Avatar's part of Orbiters - N4N0's setup requests (Toolkit's <see cref="ProjectSetupRequests"/>, contracts'
    /// Docs/project-setup.md): a gallery item installed on the avatar exactly as its Install button in the gallery does,
    /// My Avatar added to the avatar first when it has none. An item the avatar carries already is updated in place, as its
    /// Update button does (<see cref="GalleryUpdates.Start"/>: Orbiters - N4N0's Update &amp; upload), never installed twice;
    /// already at the version asked, there is nothing to do. The job runs in My Avatar's journal, so its questions show on
    /// the avatar's My Avatar Inspector and it carries on after domain reloads; the request's token leads to the job
    /// through SessionState until the job exists.
    /// </summary>
    [InitializeOnLoad]
    internal sealed class GallerySetupRequests : ProjectSetupRequests.IGalleryItems
    {
        private const string Pending = "Orbiters.MyAvatar.SetupRequest.";
        // A request that had nothing to do: "done:<message>|<version>".
        private const string Done = "done:";
        private static readonly Dictionary<string, Task> Starting = new Dictionary<string, Task>();

        static GallerySetupRequests() => ProjectSetupRequests.Gallery = new GallerySetupRequests();

        public string Start(GameObject root, int assetId, string version)
        {
            var avatar = root.GetComponent<MyAvatar>() ?? Undo.AddComponent<MyAvatar>(root);
            string token = "request-" + Guid.NewGuid().ToString("N");
            Starting[token] = StartAsync(token, avatar, assetId, version);
            return token;
        }

        private static async Task StartAsync(string token, MyAvatar avatar, int assetId, string version)
        {
            try
            {
                var asset = await GalleryApi.DetailAsync(assetId, AvatarPlatform.Current, null, CancellationToken.None);
                var release = asset?.fit?.release;
                if (release == null || asset.fit.variants == null || asset.fit.variants.Count == 0 || !asset.fit.Compatible)
                    throw new InvalidOperationException((asset?.name ?? "This item") + " has no version for this avatar on the gallery.");
                if (!string.IsNullOrEmpty(version) && version != release.version)
                    throw new InvalidOperationException($"{asset.name} {version} is no longer offered; its latest is {release.version}.");
                // On the avatar already: updated in place, or left as it is when it has that version.
                var (installed, _) = GalleryInstaller.Installed(avatar).FirstOrDefault(i => i.receipt.assetId == assetId);
                if (installed != null)
                {
                    if (installed.version == release.version)
                    {
                        SessionState.SetString(Pending + token, Done + asset.name + " " + release.version + "|" + release.version);
                        return;
                    }
                    var update = GalleryUpdates.Start(avatar, asset, installed)
                        ?? throw new InvalidOperationException(GalleryInstaller.Busy(avatar)
                            ? $"{avatar.name} is busy with another installation: ask Orbiters - N4N0 again once it ends."
                            : $"{asset.name} {release.version} could not be put in place of {installed.version} on {avatar.name}.");
                    SessionState.SetString(Pending + token, update.id);
                    Selection.activeGameObject = avatar.gameObject;
                    return;
                }
                var variant = asset.fit.variants[0];
                var job = GalleryInstaller.Start(avatar, asset, release, variant, variant.manifest?.defaultSetup);
                SessionState.SetString(Pending + token, job.id);
                // Its questions, if any, are asked on the avatar's My Avatar Inspector.
                Selection.activeGameObject = avatar.gameObject;
            }
            catch (Exception ex)
            {
                SessionState.SetString(Pending + token, "failed:" + ex.Message);
            }
        }

        public (string state, string message, string version) Status(string token)
        {
            // Unity's SessionState gives "" for a key never set, whatever default is asked: until the request has a job (its
            // gallery lookup is under way), the token reads "" (taken for a job id, every request failed at once as "lost track").
            string id = SessionState.GetString(Pending + token, null);
            if (string.IsNullOrEmpty(id)) return Starting.TryGetValue(token, out var task) && !task.IsCompleted ? ("running", null, null)
                : ("failed", "Unity reloaded before the item started installing: ask Orbiters - N4N0 again.", null);
            if (id.StartsWith("failed:", StringComparison.Ordinal)) return ("failed", id.Substring("failed:".Length), null);
            if (id.StartsWith(Done, StringComparison.Ordinal))
            {
                string said = id.Substring(Done.Length);
                int bar = said.LastIndexOf('|');
                return ("done", bar < 0 ? said : said.Substring(0, bar), bar < 0 ? null : said.Substring(bar + 1));
            }
            var job = GalleryJournal.All.FirstOrDefault(j => j.id == id);
            if (job == null) return ("failed", "My Avatar lost track of the installation: ask Orbiters - N4N0 again.", null);
            if (!job.Terminal) return ("running", job.status, null);
            if (job.stage == GalleryJob.Complete) return ("done", job.assetName + " " + job.version, job.version);
            return ("failed", job.stage == GalleryJob.Cancelled ? job.assetName + " was not added: the installation was cancelled." : job.error ?? job.status, null);
        }

        public void Show(string token)
        {
            string id = SessionState.GetString(Pending + token, null);
            var job = string.IsNullOrEmpty(id) ? null : GalleryJournal.All.FirstOrDefault(j => j.id == id);
            var avatar = job != null ? GalleryInstaller.FindAvatar(job) : null;
            if (avatar == null) return;
            Selection.activeGameObject = avatar.gameObject;
            EditorGUIUtility.PingObject(avatar.gameObject);
        }
    }
}
