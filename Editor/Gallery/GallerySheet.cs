using System;
using System.Linq;
using Orbiters.Toolkit.Editor;
using UnityEngine;
using UnityEngine.UIElements;
using UnityEngine.UIElements.Experimental;

namespace Orbiters.MyAvatar.Editor.Gallery
{
    /// <summary>
    /// A window inside the gallery page that grows out of the element it was opened from (a card, a button) to the middle
    /// of the visible part of the Inspector, over a dimmed page, and collapses back into it when closed (Escape, the close
    /// button or a click outside). Its content scrolls when taller than the Inspector.
    /// </summary>
    internal sealed class GallerySheet : VisualElement
    {
        private readonly VisualElement host, scrim, origin;
        private readonly Action closed;
        private bool closing;

        internal VisualElement Content { get; }

        private GallerySheet(VisualElement host, VisualElement origin, Action closed)
        {
            this.host = host; this.origin = origin; this.closed = closed;
            AddToClassList("gallery-sheet");
            scrim = new GalleryScrim();
            scrim.AddToClassList("gallery-scrim");
            scrim.RegisterCallback<PointerDownEvent>(evt => { if (evt.button == 0) Close(); });
            var scroll = new ScrollView(ScrollViewMode.Vertical); scroll.AddToClassList("gallery-sheet__scroll"); Add(scroll);
            Content = GalleryUI.Box("gallery-sheet__content");
            scroll.Add(Content);
            Add(GalleryUI.IconButton(IconGlyph.Close, "Close", Close, "gallery-sheet__close", "gallery-sheet__close-icon"));
            focusable = true;
            RegisterCallback<KeyDownEvent>(evt => { if (evt.keyCode == KeyCode.Escape) { Close(); evt.StopPropagation(); } });
        }

        /// <summary>Opens a sheet over <paramref name="host"/> from <paramref name="origin"/>; fill its <see cref="Content"/>.</summary>
        internal static GallerySheet Open(VisualElement host, VisualElement origin, float width, Action closed = null)
        {
            foreach (var open in host.Children().OfType<GallerySheet>().ToList()) open.Close();
            var sheet = new GallerySheet(host, origin, closed);
            host.Add(sheet.scrim);
            host.Add(sheet);
            host.pickingMode = PickingMode.Position;
            // The hierarchy can open the gallery and a question in the same event. Neither the
            // host nor the card necessarily has layout yet. Never interpolate from an unmeasured
            // rectangle: even the final frame would have NaN width, pushing Cancel off screen.
            sheet.Place(sheet.OriginOr(new Rect(0f, 40f, 40f, 40f)));
            // Grows to the middle of what the Inspector shows, animated in code: a USS transition depends on when the
            // start style was resolved and would sometimes jump straight to the end.
            sheet.RegisterCallback<GeometryChangedEvent>(Begin);
            void Begin(GeometryChangedEvent evt)
            {
                sheet.UnregisterCallback<GeometryChangedEvent>(Begin);
                if (sheet.closing) return;
                var view = sheet.FitToViewport(width);
                var start = sheet.OriginOr(new Rect(view.center.x - 20f, view.y + 40f, 40f, 40f));
                sheet.Animate(start, 320, Easing.OutBack, width);
                sheet.AddToClassList("gallery-sheet--open");
                sheet.scrim.AddToClassList("gallery-scrim--shown");
                sheet.Focus();
            }
            // As tall as its content (up to the visible part of the Inspector), also when the content changes.
            sheet.Content.RegisterCallback<GeometryChangedEvent>(_ =>
            {
                if (sheet.closing || sheet.maxHeight <= 0f) return;
                sheet.target.height = sheet.Fitted();
                // While growing, the animation reaches the new height itself.
                if (sheet.motion == null || !sheet.motion.isRunning) sheet.Place(sheet.target);
            });
            return sheet;
        }

        internal void Close()
        {
            if (closing) return;
            closing = true;
            AddToClassList("gallery-sheet--closing");
            RemoveFromClassList("gallery-sheet--open");
            scrim.RemoveFromClassList("gallery-scrim--shown");
            if (Measured(layout))
            {
                target = OriginOr(new Rect(layout.center, Vector2.one * 40f));
                Animate(layout, 200, Easing.InQuad);
            }
            schedule.Execute(() =>
            {
                scrim.RemoveFromHierarchy();
                RemoveFromHierarchy();
                if (!host.Children().OfType<GallerySheet>().Any()) host.pickingMode = PickingMode.Ignore;
                closed?.Invoke();
            }).StartingIn(210);
        }

        private float maxHeight;
        private Rect target;

        private ValueAnimation<float> motion;

        // From a rectangle to the current target, which may still change (the content's height) while it runs.
        private void Animate(Rect from, int milliseconds, Func<float, float> easing, float openingWidth = 0f)
        {
            motion?.Stop();
            Place(from);
            motion = experimental.animation.Start(0f, 1f, milliseconds, (_, t) =>
            {
                // The Inspector scrolls as the gallery replaces the previous page. The first
                // measured viewport can be several screens away by the end of the transition.
                if (openingWidth > 0f) FitToViewport(openingWidth);
                Place(Lerp(from, target, t));
            }).Ease(easing).KeepAlive();
        }

        private Rect FitToViewport(float width)
        {
            var view = Visible();
            float w = Mathf.Min(width, Mathf.Max(1f, view.width - 24f));
            maxHeight = Mathf.Clamp(view.height - 40f, 220f, 680f);
            target = new Rect(view.center.x - w / 2f, view.y + 20f, w, Fitted());
            return view;
        }

        private static Rect Lerp(Rect a, Rect b, float t) =>
            new Rect(Mathf.LerpUnclamped(a.x, b.x, t), Mathf.LerpUnclamped(a.y, b.y, t), Mathf.LerpUnclamped(a.width, b.width, t), Mathf.LerpUnclamped(a.height, b.height, t));

        private float Fitted() => Mathf.Min(maxHeight, Mathf.Max(120f, Content.layout.height + 2f));

        private void Place(Rect rect)
        {
            style.left = rect.x; style.top = rect.y; style.width = rect.width; style.height = rect.height;
        }

        private static bool Measured(Rect rect) => float.IsFinite(rect.x) && float.IsFinite(rect.y)
            && float.IsFinite(rect.width) && rect.width > 0f && float.IsFinite(rect.height) && rect.height > 0f;

        private Rect OriginOr(Rect fallback)
        {
            if (origin?.panel == null || origin.panel != host.panel) return fallback;
            var world = origin.worldBound;
            if (!Measured(world)) return fallback;
            var local = new Rect(host.WorldToLocal(world.min), world.size);
            return Measured(local) ? local : fallback;
        }

        // The part of the page the Inspector shows right now, in the host's coordinates.
        private Rect Visible()
        {
            var bounds = host.layout;
            var scroll = host.GetFirstAncestorOfType<ScrollView>();
            if (scroll == null) return new Rect(0, 0, bounds.width, Mathf.Min(bounds.height, 720f));
            var viewport = scroll.contentViewport.worldBound;
            var min = host.WorldToLocal(viewport.min);
            // The page slides in horizontally. Its temporary translation must not reduce
            // the final width of the sheet or leave it off-centre when the slide finishes.
            float width = Mathf.Min(bounds.width, viewport.width);
            float x = Mathf.Clamp(min.x, 0f, bounds.width - width);
            var visible = Rect.MinMaxRect(x, Mathf.Max(0f, min.y), x + width, Mathf.Min(bounds.height, min.y + viewport.height));
            return !Measured(visible) || visible.height < 200f ? new Rect(0, 0, bounds.width, Mathf.Min(bounds.height, 720f)) : visible;
        }
    }

    /// <summary>
    /// The dimmed page behind a sheet: solid black at 60 %, fading in over its top <see cref="Fade"/> pixels so it melts
    /// into the tool's header instead of ending on a hard line. UI Toolkit has no gradients: two quads with vertex colours.
    /// </summary>
    internal sealed class GalleryScrim : VisualElement
    {
        internal const float Fade = 80f;
        private static readonly Color32 Solid = new Color32(0, 0, 0, 153), Transparent = new Color32(0, 0, 0, 0);

        internal GalleryScrim() { generateVisualContent += Draw; }

        private void Draw(MeshGenerationContext context)
        {
            var r = contentRect;
            if (r.width <= 0f || r.height <= 0f) return;
            float edge = r.yMin + Mathf.Min(Fade, r.height);
            Vertex V(float x, float y, Color32 color) => new Vertex { position = new Vector3(x, y, Vertex.nearZ), tint = color };
            var mesh = context.Allocate(8, 12);
            mesh.SetAllVertices(new[]
            {
                V(r.xMin, r.yMin, Transparent), V(r.xMax, r.yMin, Transparent), V(r.xMax, edge, Solid), V(r.xMin, edge, Solid),
                V(r.xMin, edge, Solid), V(r.xMax, edge, Solid), V(r.xMax, r.yMax, Solid), V(r.xMin, r.yMax, Solid),
            });
            mesh.SetAllIndices(new ushort[] { 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7 });
        }
    }
}
