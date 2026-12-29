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
            c.Text(finder.Query.Length > 0 ? Look.Fit(c, $"You don't have \"{finder.Query}\".", w, 13) : "You don't have anything yet.", x, y + 4 * s, 13, t.PaperLight);
            c.Text(finder.Query.Length > 0 ? "Try fewer letters, or only one of the words." : "What's in your chests and on your people shows up here.", x, y + 24 * s, 12, t.GreyedBright);
            return;
        }

        var chosen = finder.Chosen;
        float bottom = r.Y + r.Height - pad, rowH = 27 * s, headH = 19 * s, between = 14 * s, listH = bottom - y - headH;
        if (chosen is not null) listH = (listH - headH - between) * 0.6f;
        Look.Heading(c, finder.Query.Length == 0 ? "Everything you have" : "Found", x, y);
        Look.Right(c, finder.Results.Count == 1 ? "1 kind" : $"{finder.Results.Count} kinds", x + w, y, 11, t.GreyedBright);
        y += headH;
        Look.List(c, "items", new UiRect(x, y, w, listH), finder.Results.Count, rowH, (i, row) =>
        {
            var entry = finder.Results[i];
            bool on = entry.Name == chosen?.Name;
            if (Look.Row(c, "item" + i, row, on, entry.Places.Count == 1 ? "Click to go there" : "Click to go there, click again for the next place")) finder.Pick(entry);
            Line(c, row, entry.Name, entry.Total, on);
        });
        if (chosen is null) return;
        y += listH + between;

        Look.Heading(c, "Where it is, nearest first", x, y);
        y += headH;
        var sorted = Nearest(chosen, finder.Camera);
        Look.List(c, "places", new UiRect(x, y, w, bottom - y), sorted.Count, rowH, (i, row) =>
        {
            var place = sorted[i];
            if (Look.Row(c, "place" + i, row, false, "Click to go there")) finder.GoTo = place;
            Line(c, row, Where(place), place.Count, false);
        });
    }

    // The name on the left and how many on the right, so both can be read straight down
    static void Line(IMeitouCanvas c, UiRect row, string name, int count, bool on)
    {
        float s = c.Scale, ty = row.Y + (row.Height - 14 * s) / 2;
        float wide = Look.Right(c, count.ToString("N0"), row.X + row.Width - 10 * s, ty, 13, c.Tokens.BrassLight);
        c.Text(Look.Fit(c, name, row.Width - wide - 32 * s, 13), row.X + 10 * s, ty, 13, on ? c.Tokens.PaperLight : c.Tokens.Main);
    }

    static string Where(Place place) => place.Kind switch
    {
        PlaceKind.Person => place.Name + "'s inventory",
        PlaceKind.Ground => "On the ground",
        _ => place.Name,
    };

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
