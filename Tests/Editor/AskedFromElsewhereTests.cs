using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.TestTools;

namespace Orbiters.MyAvatar.Editor.Tests
{
    /// <summary>What another view (Mixer's Hierarchy, My Custom Base) asks of the avatar's Inspector.</summary>
    public class AskedFromElsewhereTests
    {
        private GameObject root;
        private MyAvatar avatar;
        private bool expanded;
        private EditorWindow inspector;

        [SetUp]
        public void SetUp()
        {
            root = new GameObject("Asked avatar", typeof(Animator));
            avatar = root.AddComponent<MyAvatar>();
            expanded = InternalEditorUtility.GetIsInspectorExpanded(avatar);
        }

        [TearDown]
        public void TearDown()
        {
            if (avatar) InternalEditorUtility.SetIsInspectorExpanded(avatar, expanded);
            foreach (var window in Resources.FindObjectsOfTypeAll<EditorWindow>().Where(w => w.GetType().Name == "PropertyEditor").ToList()) window.Close();
            if (inspector) inspector.Close();
            Selection.activeObject = null;
            if (root) Object.DestroyImmediate(root);
        }

        [UnityTest]
        public IEnumerator AFoldedMyAvatarIsUnfoldedAndDoesWhatWasAsked([Values(true, false)] bool selectedBefore)
        {
            InternalEditorUtility.SetIsInspectorExpanded(avatar, false);
            inspector = (EditorWindow)ScriptableObject.CreateInstance(typeof(UnityEditor.Editor).Assembly.GetType("UnityEditor.InspectorWindow"));
            inspector.Show();
            if (selectedBefore)
            {
                Selection.activeGameObject = root;
                for (int i = 0; i < 20; i++) yield return null;
            }
            new MyAvatarObjectTool().ShowReplace(root);
            double until = EditorApplication.timeSinceStartup + 9;
            while (MyAvatarObjectTool.Asked(avatar) && EditorApplication.timeSinceStartup < until) yield return null;
            Assert.That(MyAvatarObjectTool.Asked(avatar), Is.False, "No Inspector took what was asked.");
            Assert.That(Resources.FindObjectsOfTypeAll<MyAvatarEditor>().Any(e => e.Avatar == avatar && e.Live), Is.True, "My Avatar shows its page.");
            Assert.That(Resources.FindObjectsOfTypeAll<EditorWindow>().Any(w => w.GetType().Name == "PropertyEditor"), Is.False,
                "The Inspector showing the avatar does it: no window of its own.");
        }
    }
}
