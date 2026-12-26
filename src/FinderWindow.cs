using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Hud;
using Meitou.Game.Ui.Kit;
using Meitou.Modding;

namespace ItemFinder;

// The search window in the Meitou HUD's own style: the box, the items that match, and where the chosen one is
static class FinderWindow
{
    internal const string Id = "find";
    const float Width = 420, Height = 500;
    const ulong Box = 0x51F1_7E00_0000_0001, Clear = 0x51F1_7E00_0000_0002;

    // The canvas mods get has no text box, so this uses the game's own search box behind it
    static readonly FieldInfo? Behind = typeof(ModKitCanvasAdapter).GetField("<canvas>P", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
    static KitInput? _input;
    static bool _noBox, _broken;

    static Entry? _sortedFor;
    static Vector3 _sortedAt;
    static List<Place> _sorted = [];

    public static void Register(ModContext context, Finder finder)
    {
        // OpenWindow finds the window under its plain name since Meitou 0.47, and under the long one before that. Only one of the two ever opens
        foreach (string name in new[] { Id, "mod:" + context.Id + ":" + Id })
            context.MeitouUi.AddPanel(name, new MeitouPanelOptions("Find an item", Width, Height), (_, canvas, rect) => DrawSafely(context, finder, canvas, rect));
        ModMenu.Add(context, "find", 12, quick: false, (canvas, rect, menu) =>
        {
            bool pressed = canvas.Button("find-pill", rect, menu ? "Find an item" : "Find", selected: context.Interface.IsWindowOpen(Id),
                tooltip: "Find an item in your base, on your people or on the ground");
            if (pressed) finder.Toggle();
            return pressed;
        });
    }

    // The window is gone: give the keyboard back to the game
    public static void LetGo()
    {
        if (_input is { } input && input.EditingId == Box) input.CancelEdit();
        (_input, _sortedFor, _sorted) = (null, null, []);
    }

    // Opening the window again tries again
    public static void TryAgain() => _broken = false;

    // The game keeps a window shut for good once drawing it fails, so a failure stays in here: it goes in the log and the window says so
    static void DrawSafely(ModContext context, Finder finder, IMeitouCanvas c, UiRect r)
    {
        if (!_broken)
        {
            try
            {
                Draw(context, finder, c, r);
                return;
            }
            catch (Exception e)
            {
                _broken = true;
                context.LogError("The window failed: " + e);
            }
        }
        float s = c.Scale;
        c.Text("Something went wrong. Close this and open it again.", r.X + 10 * s, r.Y + 30 * s, 12, c.Tokens.BadBright);
        c.Text("If it keeps happening, send me Meitou's log.txt.", r.X + 10 * s, r.Y + 50 * s, 12, c.Tokens.GreyedBright);
    }

    static void Draw(ModContext context, Finder finder, IMeitouCanvas c, UiRect r)
    {
        float s = c.Scale, pad = 10 * s, x = r.X + pad, y = r.Y + pad * 0.5f, w = r.Width - 2 * pad;
        var t = c.Tokens;
        var box = new UiRect(x, y, w, 30 * s);
        if (!_noBox)
        {
            try { SearchBox(finder, c, box); }
            catch (Exception e) when (e is MissingMemberException or TypeLoadException or InvalidOperationException)
            {
                _noBox = true;
                context.LogError("The search box doesn't work in this Meitou version: " + e.Message);
            }
        }
        if (_noBox)
        {
            c.Text("Item Finder needs an update for this Meitou version.", x, y + 6 * s, 12, t.BadBright);
            return;
        }
        y += 38 * s;

        if (finder.Results.Count == 0)
        {
            c.Text(finder.Query.Length > 0 ? "You don't have anything like that." : "Nothing here yet.", x, y, 12, t.GreyedBright);
            return;
        }

        var chosen = finder.Chosen;
        float bottom = r.Y + r.Height - pad, rowH = 26 * s, gap = 4 * s, headH = 20 * s, listH = bottom - y - headH;
        if (chosen is not null) listH = (listH - headH - gap) * 0.62f;
        c.Text(finder.Query.Length == 0 ? "Everything you have" : "Items", x, y, 12, t.BrassLight, true);
        y += headH;
        Rows(c, "items", new UiRect(x, y, w, listH), rowH, gap, finder.Results.Count, (i, row) =>
        {
            var entry = finder.Results[i];
            if (c.Button("item" + i, row, $"{entry.Name} ({entry.Total})", selected: entry.Name == chosen?.Name,
                tooltip: entry.Places.Count == 1 ? "Click to go there" : "Click to go there, click again for the next place")) finder.Pick(entry);
        });
        if (chosen is null) return;
        y += listH + gap;

        c.Text("Where", x, y, 12, t.BrassLight, true);
        y += headH;
        var sorted = Nearest(chosen, finder.Camera);
        Rows(c, "places", new UiRect(x, y, w, bottom - y), rowH, gap, sorted.Count, (i, row) =>
        {
            var place = sorted[i];
            if (c.Button("place" + i, row, $"{place.Count} in {Where(place)}", tooltip: "Click to go there")) finder.GoTo = place;
        });
    }

    static string Where(Place place) => place.Kind switch
    {
        PlaceKind.Person => place.Name + "'s inventory",
        PlaceKind.Ground => "a pile on the ground",
        _ => place.Name,
    };

    // Only the rows in view are drawn, so a long list costs no more than a short one
    static void Rows(IMeitouCanvas c, string id, UiRect well, float rowH, float gap, int count, Action<int, UiRect> draw)
    {
        float content = count * (rowH + gap) + gap;
        float offset = c.BeginScrollWell(id, well, content);
        try
        {
            int first = Math.Max(0, (int)(offset / (rowH + gap))), last = Math.Min(count - 1, (int)((offset + well.Height) / (rowH + gap)) + 1);
            for (int i = first; i <= last; i++)
            {
                float y = well.Y + gap + i * (rowH + gap) - offset;
                if (y >= well.Y - 1 && y + rowH <= well.Y + well.Height + 1) draw(i, new UiRect(well.X + gap, y, well.Width - 20 * c.Scale, rowH));
            }
        }
        finally { c.EndScrollWell(); }
        ScrollBar(c, well, content, offset);
    }

    // The scroll well takes the wheel and a drag on its right edge but draws no bar, so this draws one where the game takes the drag
    static void ScrollBar(IMeitouCanvas c, UiRect well, float content, float offset)
    {
        float most = content - well.Height;
        if (most <= 1) return;
        float s = c.Scale, track = MathF.Max(16, well.Height - 8), thumb = Math.Clamp(track * well.Height / content, MathF.Min(track, 20), track);
        float x = well.X + well.Width - 9 * s;
        c.Well(new UiRect(x, well.Y + 4, 6 * s, track), 3 * s);
        c.PaperCard(new UiRect(x, well.Y + 4 + offset / most * (track - thumb), 6 * s, thumb), 3 * s);
    }

    // Sorted again when the item changes or the camera has moved a good bit, not every frame
    static List<Place> Nearest(Entry entry, Vector3 camera)
    {
        if (ReferenceEquals(entry, _sortedFor) && Vector3.DistanceSquared(camera, _sortedAt) < 200 * 200) return _sorted;
        (_sortedFor, _sortedAt) = (entry, camera);
        return _sorted = [.. Places.InOrder(entry, camera)];
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void SearchBox(Finder finder, IMeitouCanvas c, UiRect rect)
    {
        if (Behind?.GetValue(c) is not KitCanvas canvas) throw new InvalidOperationException("the canvas is different");
        _input = canvas.Input;
        if (finder.FocusBox)
        {
            finder.FocusBox = false;
            _input.BeginEdit(Box, finder.Query, rect);
        }
        finder.Query = MeitouPanelHelpers.DrawSearchBox(canvas, Box, Clear, rect, finder.Query, "Search items", c.Scale);
    }
}
