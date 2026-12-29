using UnityEngine;
using UnityEngine.UIElements;

namespace Orbiters.MyAvatar.Editor
{
    // A section of the My Avatar inspector laid out like the thumbnail studio: a title with room for small actions, then
    // its content, in one card unless the section lays out its own cards. A section without a title shows only its body.
    internal class AvatarSection : VisualElement
    {
        internal VisualElement Body { get; }
        internal VisualElement Actions { get; }

        internal AvatarSection(string title, bool card = true)
        {
            AddToClassList("avatar-section");
            var header = new VisualElement(); header.AddToClassList("avatar-section__header"); Add(header);
            var label = new Label(title); label.AddToClassList("section-title"); label.AddToClassList("avatar-section__title"); header.Add(label);
            Actions = new VisualElement(); Actions.AddToClassList("avatar-section__actions"); header.Add(Actions);
            if (string.IsNullOrEmpty(title)) header.style.display = DisplayStyle.None;
            Body = new VisualElement(); Body.AddToClassList(card ? "avatar-card" : "avatar-section__body"); Add(Body);
        }

        /// <summary>
        /// Shows a section's note (hidden when empty), orange for a warning. A warning that just appeared also goes to My
        /// Avatar's diagnostics, without the avatar's and its objects' names (<see cref="MyAvatarIssueReporter.ShownOnAvatar"/>);
        /// the same warning shown again does not, nor one that was reported where it happened (<paramref name="report"/> false).
        /// </summary>
        internal static void ShowNote(Label note, string text, bool warning, string section, Component avatar, bool report = true)
        {
            bool appeared = report && warning && !string.IsNullOrEmpty(text) && (note.text != text || !note.ClassListContains("warning"));
            note.text = text ?? string.Empty;
            note.EnableInClassList("warning", warning);
            note.style.display = string.IsNullOrEmpty(text) ? DisplayStyle.None : DisplayStyle.Flex;
            if (appeared) MyAvatarIssueReporter.ShownOnAvatar(section, text, avatar);
        }
    }
}
