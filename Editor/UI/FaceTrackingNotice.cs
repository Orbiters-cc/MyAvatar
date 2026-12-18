using System;
using UnityEditor;
using UnityEngine.UIElements;

namespace Orbiters.MyAvatar.Editor
{
    /// <summary>
    /// The notice at the top of the card while the avatar's face tracking needs a look (made for another body after a
    /// version swap, set up twice): what is wrong in a line, its fix and a way to the face tracking card further down,
    /// where the rest is said. Fed by <see cref="FaceTrackingSection"/>, which reads the avatar; hidden otherwise. The same
    /// notice as <see cref="AnimationPathsNotice"/>.
    /// </summary>
    internal sealed class FaceTrackingNotice : VisualElement
    {
        private const string Sheet = "Packages/orbiters.myavatar/Editor/UI/checks.uss";
        private string shown;

        internal FaceTrackingNotice()
        {
            ToolHero.Style(this);
            if (AssetDatabase.LoadAssetAtPath<StyleSheet>(Sheet) is StyleSheet sheet) styleSheets.Add(sheet);
            AddToClassList("chk");
            AddToClassList("chk-notice");
            style.display = DisplayStyle.None;
        }

        /// <summary>Shows what is wrong; <paramref name="fix"/> (its label and what it does) is the primary button when given.</summary>
        internal void Show(string title, string detail, string fixText, Action fix, string fixTip, Action reveal)
        {
            string key = title + "|" + detail + "|" + fixText;
            if (key == shown && childCount > 0) return;
            shown = key;
            Clear();
            style.display = DisplayStyle.Flex;
            var row = new VisualElement(); row.AddToClassList("chk-issue"); Add(row);
            var dot = new VisualElement(); dot.AddToClassList("chk-issue__dot"); dot.AddToClassList("chk-issue__dot--warning"); row.Add(dot);
            var texts = new VisualElement(); texts.AddToClassList("chk-issue__texts"); row.Add(texts);
            var heading = new Label(title); heading.AddToClassList("chk-issue__title"); texts.Add(heading);
            var text = new Label(detail); text.AddToClassList("chk-issue__detail"); texts.Add(text);
            var actions = new VisualElement(); actions.AddToClassList("chk-notice__actions"); texts.Add(actions);
            if (fix != null)
            {
                var primary = MyAvatarEditor.PressButton(fixText, () => { foreach (var b in this.Query<Button>().ToList()) b.SetEnabled(false); fix(); });
                primary.AddToClassList("ft-primary"); primary.AddToClassList("chk-notice__primary");
                primary.tooltip = fixTip;
                actions.Add(primary);
            }
            var show = MyAvatarEditor.PressButton("Show face tracking", reveal);
            show.AddToClassList(fix != null ? "ft-ghost" : "ft-primary");
            if (fix == null) show.AddToClassList("chk-notice__primary");
            show.tooltip = "Scroll to the Face tracking card, where the rest is said.";
            actions.Add(show);
        }

        internal void Hide()
        {
            shown = null;
            Clear();
            style.display = DisplayStyle.None;
        }
    }
}
