using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data.Ui;
using Meitou.Game.Ui;
using Meitou.Modding;
using Meitou.Simulation;

namespace ItemFinder;

// What is searched for and what is shown for it. Each frame the places of the chosen item are outlined and labelled; the search itself only runs
// when the text or the list changes. All of it runs on the host's thread
sealed class Finder(ModContext context) : IUiExtension
{
    const int MaxOutlines = 300, MaxLabels = 100;
    const float TextH = 33.3f;   // two lines of label text, in pixels on a 1080p screen
    static readonly Vector4 Found = new(1f, 0.78f, 0.25f, 1);

    sealed record Label(Vector2 At, string Name, string Count, float Distance);

    string _query = "";
    string? _picked;                    // the item clicked in the list, null: the best match
    ItemIndex _searched = ItemIndex.Empty;
    string _searchedFor = "";
    long _asked;
    bool _open, _noWindow;
    List<Label> _labels = [];
    readonly Dictionary<string, float> _widths = new(StringComparer.Ordinal);
    float _widthsFor;
    string? _showing;                   // the item on screen, and how many of its places so far: they come a few a frame, so nothing stops
    int _shown;
    string _style = "";

    // People move, so their place is followed from what the screen shows
    WorldSnapshot? _peopleOf;
    Entry? _peopleFor;
    readonly Dictionary<CharacterId, (Vector3 Before, Vector3 Now)> _people = [];

    public string Id => "itemfinder";
    public IReadOnlyList<Entry> Results { get; private set; } = [];
    public Entry? Chosen { get; private set; }
    public Vector3 Camera { get; private set; }
    public bool FocusBox { get; set; }

    public string Query
    {
        get => _query;
        set
        {
            if (_query == value) return;
            _query = value;
            Forget();
        }
    }

    public void Toggle()
    {
        if (context.Interface.IsWindowOpen(FinderWindow.Id)) context.Interface.CloseWindow(FinderWindow.Id);
        else if (context.Interface.OpenWindow(FinderWindow.Id))
        {
            FocusBox = true;
            FinderWindow.TryAgain();
            IndexSystem.Wanted = true;
            Ask();
        }
        else _noWindow = true;
    }

    // A click on an item: the camera goes to the nearest container that has it, and each click after that to the next one
    public void Pick(Entry entry)
    {
        if (_picked != entry.Name || _tour.Count == 0)
        {
            _tour = [.. Places.InOrder(entry, Camera).Select(Key)];
            Stop = -1;
        }
        _picked = entry.Name;
        Chosen = entry;
        // Places come and go while you click: skip those that are gone, and start over when a new one isn't on the tour
        for (int tries = 0; tries < _tour.Count; tries++)
        {
            Stop = (Stop + 1) % _tour.Count;
            if (entry.Places.FirstOrDefault(p => Key(p) == _tour[Stop]) is not { } place) continue;
            GoTo = place;
            return;
        }
        _tour = [];
    }

    // The order the clicks go in, kept while the same item is clicked, since the camera moves and the list is made again
    List<(PlaceKind, string, CharacterId, Vector3)> _tour = [];
    public int Stop { get; private set; } = -1;

    static (PlaceKind, string, CharacterId, Vector3) Key(Place p) =>
        (p.Kind, p.Id, p.Who, p.Kind == PlaceKind.Ground ? p.Position : default);

    void Forget()
    {
        _picked = null;
        _tour = [];
        Stop = -1;
    }

    // Has the list made now. Needed while paused, when the simulation's own turns don't come
    void Ask()
    {
        _asked = Environment.TickCount64;
        context.Enqueue(new RefreshCommand { Tick = context.Tick });
    }

    public void Register(UiRegistration registration)
    {
        _style = registration.RegisterStyle("found", new UiStyle
        {
            Background = new Vector4(0.05f, 0.04f, 0.035f, 0.85f), Text = new Vector4(0.93f, 0.91f, 0.86f, 1), TextAlign = "Center",
            FontName = "Kenshi_StandardFont_Medium", TextScale = 0.9f,
        });
        registration.Contribute(UiSlots.Overlay, Build);
    }

    // Only the classic interface can't show the window. Versions before 0.51 don't say which one is on
    string WhyNot() => typeof(MeitouUiApi).GetProperty("Active")?.GetValue(context.MeitouUi) is false
        ? "Item Finder only works with the Meitou interface, not the classic one."
        : "Item Finder can't open its window. Meitou's log.txt says why.";

    public void Frame(ModFrame frame)
    {
        bool open = context.Interface.IsWindowOpen(FinderWindow.Id);
        if (_noWindow)
        {
            _noWindow = false;
            frame.Notify(WhyNot(), error: true);
        }
        if (open != _open)
        {
            _open = open;
            IndexSystem.Wanted = open;
            if (!open)
            {
                FinderWindow.LetGo();
                Forget();
                _labels = [];
                _showing = null;
                (Results, Chosen, _searched, _searchedFor) = ([], null, ItemIndex.Empty, "");
                _people.Clear();
                (_peopleOf, _peopleFor) = (null, null);
                IndexSystem.Published = ItemIndex.Empty;    // let the memory go
            }
        }
        if (!open) return;

        MoveCamera(frame);
        Camera = frame.CameraTarget;
        if (frame.Paused && Environment.TickCount64 - _asked > 1000) Ask();
        Refresh();
        if (Chosen is not { } chosen || frame.TitleOpen || frame.BuildModeActive)
        {
            if (_labels.Count > 0) _labels = [];
            _showing = null;
            return;
        }

        Follow(frame, chosen);
        if (_showing != chosen.Name) (_showing, _shown) = (chosen.Name, 0);
        _shown = Math.Min(chosen.Places.Count, _shown + Math.Max(3, chosen.Places.Count / 20));
        var labels = new List<Label>(Math.Min(chosen.Places.Count, MaxLabels));
        int outlined = 0;
        for (int i = 0; i < _shown; i++)
        {
            var place = chosen.Places[i];
            if (place.Id.Length > 0 && outlined < MaxOutlines && frame.Outline(place.Id, Found)) outlined++;
            if (labels.Count >= MaxLabels) continue;
            var at = place.Position;
            if (place.Kind == PlaceKind.Person && _people.TryGetValue(place.Who, out var moved)) at = Vector3.Lerp(moved.Before, moved.Now, frame.Alpha);
            float up = place.Kind == PlaceKind.Ground ? 5 : 25;
            if (frame.Project(at + new Vector3(0, up, 0)) is { } spot) labels.Add(new Label(spot, place.Name, $"{place.Count}", Vector3.DistanceSquared(at, Camera)));
        }
        labels.Sort((a, b) => b.Distance.CompareTo(a.Distance));    // the nearest on top
        _labels = labels;
    }

    void Refresh()
    {
        var index = IndexSystem.Published;
        if (ReferenceEquals(index, _searched) && _query == _searchedFor) return;
        (_searched, _searchedFor) = (index, _query);
        Results = Search.Find(index, _query);
        // The best match lights up as you type. With nothing typed, only what you click does
        Chosen = Results.FirstOrDefault(e => e.Name == _picked) ?? (_query.Length > 0 ? Results.FirstOrDefault() : null);
    }

    void Follow(ModFrame frame, Entry chosen)
    {
        if (ReferenceEquals(frame.Snapshot, _peopleOf) && ReferenceEquals(chosen, _peopleFor)) return;
        (_peopleOf, _peopleFor) = (frame.Snapshot, chosen);
        _people.Clear();
        foreach (var place in chosen.Places)
            if (place.Kind == PlaceKind.Person) _people[place.Who] = (place.Position, place.Position);
        if (_people.Count == 0) return;
        foreach (var c in frame.PreviousSnapshot.Characters)
            if (_people.ContainsKey(c.Id)) _people[c.Id] = (c.Position, c.Position);
        foreach (var c in frame.Snapshot.Characters)
            if (_people.TryGetValue(c.Id, out var was)) _people[c.Id] = (was.Before, c.Position);
    }

    // Moves the camera to a place in the list. The game has no call for this for mods, so a version that changed it just doesn't move
    public Place? GoTo { get; set; }

    void MoveCamera(ModFrame frame)
    {
        if (GoTo is not { } place) return;
        GoTo = null;
        var at = place.Kind == PlaceKind.Person && _people.TryGetValue(place.Who, out var moved) ? moved.Now : place.Position;
        try { Move(frame, at); }
        catch (Exception e) when (e is MissingMemberException or TypeLoadException) { context.LogError("Can't move the camera in this Meitou version."); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Move(ModFrame frame, Vector3 at)
    {
        var camera = frame._host.Session.Camera;
        var view = camera.Current;
        frame.Ui.Follow = null;
        camera.Place(new Vector2(at.X, at.Z), view.Yaw, view.Pitch, view.Distance, at.Y);
    }

    // How tall two lines of label text are, and how much bigger that is than on a 1080p screen. The game makes the text bigger on larger screens
    // and with the interface scale, so everything around it has to follow
    static (float Text, float Scale) Size(UiFrameContext frame)
    {
        float text = 0;
        try { text = frame.Measure("A\nA", "Kenshi_StandardFont_Medium", 0.9f).Y; }
        catch (Exception) { }
        if (text <= 0) text = TextH * MathF.Max(1, frame.Viewport.Height / 1080);
        return (text, text / TextH);
    }

    UiNode Build(UiFrameContext frame)
    {
        var vp = frame.Viewport;
        if (_labels.Count == 0) return new UiNode("itemfinder") { Placement = new UiPlacement(vp.Width, vp.Height, vp.X, vp.Y), Pickable = false, Visible = false };
        var (text, s) = Size(frame);
        if (text != _widthsFor)
        {
            _widthsFor = text;
            _widths.Clear();
        }
        float labelH = MathF.Ceiling(text + 2 * s);
        var root = new UiNode("itemfinder") { Placement = new UiPlacement(vp.Width, vp.Height, vp.X, vp.Y), Pickable = false, Animated = true };
        for (int i = 0; i < _labels.Count; i++)
        {
            var l = _labels[i];
            float w = MathF.Max(Width(frame, l.Name), Width(frame, l.Count)) + 16 * s, x = l.At.X - vp.X - w / 2, y = l.At.Y - vp.Y - labelH;
            if (x + w < 0 || y + labelH < 0 || x > vp.Width || y > vp.Height) continue;
            root.Children.Add(new UiNode("f" + i, UiNodeKind.Label)
            {
                Placement = new UiPlacement(w, labelH, x, y), Style = _style, Pickable = false, Animated = true, Text = $"{l.Name}\n#FFC740{l.Count}",
            });
        }
        return root;
    }

    // Remembered, since the same labels come back each frame
    float Width(UiFrameContext frame, string text)
    {
        if (_widths.TryGetValue(text, out float width)) return width;
        try { width = frame.Measure(text, "Kenshi_StandardFont_Medium", 0.9f).X; }
        catch (Exception) { width = text.Length * 7.2f; }
        if (_widths.Count > 2000) _widths.Clear();
        return _widths[text] = width;
    }
}
