using System.Diagnostics;
using System.Numerics;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Items;
using Meitou.Simulation.Network;
using Meitou.Simulation.Population;

namespace ItemFinder;

// Asks for a fresh list right away, also while the game is paused
public sealed record RefreshCommand : SimCommand, IPausedCommand;

sealed class RefreshCodec : ICommandCodec<RefreshCommand>
{
    public void Write(BinaryWriter writer, RefreshCommand command) { }
    public RefreshCommand Read(BinaryReader reader, long tick) => new() { Tick = tick };
}

// One simulation side for each clan
sealed class IndexClans(Func<IndexSystem> make) : PerClan<ItemIndex>(make), IPausedCommandHandler
{
    protected override object Send(List<(int Clan, ItemIndex View)> all) => Coop<ItemIndex>.Send(all);
}

// Lists what you own and where, only while the window is open. It reads the world and changes nothing, so nothing is saved either
sealed class IndexSystem(PopulationSystem? population, string folder) : IClanBrain<ItemIndex>
{
    const long EveryMs = 500;       // real time, so game speed doesn't make it work harder

    internal static volatile bool Wanted;
    internal static volatile ItemIndex Published = ItemIndex.Empty;

    readonly Dictionary<string, (string Name, string Lower, string[] Words)> _names = new(StringComparer.Ordinal);
    readonly Dictionary<string, Building> _items = new(StringComparer.OrdinalIgnoreCase);
    long _next;

    // An item while the list is being made. Slot: where the place being read is in Places, so its stacks add up
    sealed class Building
    {
        public int Total, Read = -1;
        public readonly List<Place> Places = [];
    }

    public ItemIndex Shown => Published;

    object IClanBrain<ItemIndex>.Blank => ItemIndex.Empty;

    object IClanBrain<ItemIndex>.Screen
    {
        get => Shown;
        set => Put((ItemIndex)value);
    }

    // On a player's side of a shared game
    internal static void Receive(WorldSnapshot snapshot) => Coop<ItemIndex>.Receive(snapshot, Put);

    static void Put(ItemIndex got) => Published = got;

    public void Ready(World world, bool fromSave)
    {
        Published = ItemIndex.Empty;
        _next = 0;
    }

    public void SlowWorld(World world)
    {
        Test(world);
        if (!Wanted && !Coop.Asked)
        {
            if (Coop.Server(world) && Published.Entries.Count > 0) Published = ItemIndex.Empty;     // nobody has the window open
            return;
        }
        if (Environment.TickCount64 >= _next) Make(world);
    }

    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        foreach (var command in commands)
            if (command is RefreshCommand)
            {
                Coop.Ask(world);
                if (Wanted || Coop.Asked && Environment.TickCount64 >= _next) Make(world);
                return;
            }
    }

    void Make(World world)
    {
        _items.Clear();
        int player = Clan.Faction, reading = 0;

        foreach (var machine in world.Machines.All)
        {
            if (world.Buildings.Find(machine.Site) is not { Complete: true } site || site.Owner != player) continue;
            var place = new Place(PlaceKind.Building, site.Id, CharacterId.None, site.CustomName is { Length: > 0 } custom ? custom : site.Name, site.Position, 0);
            reading++;
            if (machine.Storage is { } storage) Add(storage, place, reading);
            if (machine.Craft is { } craft)
                foreach (var item in craft.Done) Add(item, place, reading);
            if (machine.Output is { Count: > 0 } output) Add(RecordName(output.Recipe.Item), output.Count, place, reading);
            foreach (var input in machine.Inputs)
                if (input.Count > 0) Add(RecordName(input.Item), input.Count, place, reading);
        }

        foreach (var fixture in world.Fixtures.All)
        {
            if (fixture.Contents is not { Items.Count: > 0 } contents || fixture.Owner != player) continue;
            Add(contents, new Place(PlaceKind.Container, fixture.Id, CharacterId.None, RecordName(fixture.RecordId), fixture.Position, 0), ++reading);
        }

        var table = world.Characters;
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (Clan.Ours(world, slot) is not { IsPlayer: true, Inventory: { } carried } cold || cold.Faction != player) continue;
            Add(carried, new Place(PlaceKind.Person, "", table.IdOf(slot), cold.Name, table.Next[slot].Position, 0), ++reading);
        }

        foreach (var ground in world.GroundItems.All)
        {
            if (ground.OwnedBy >= 0 && ground.OwnedBy != player) continue;
            var place = new Place(PlaceKind.Ground, "", CharacterId.None, "On the ground", ground.Position, 0);
            reading++;
            Add(ground.Item, place, reading);
            if (ground.Item.Contents is { } inside) Add(inside, place, reading);
        }

        var entries = new List<Entry>(_items.Count);
        foreach (var (name, item) in _items)
        {
            var (shown, lower, words) = Name(name);
            entries.Add(new Entry(shown, lower, words, item.Total, item.Places));
        }
        Published = new ItemIndex(entries);
        _next = Environment.TickCount64 + EveryMs;
    }

    void Add(Inventory inventory, Place place, int reading)
    {
        foreach (var item in inventory.Items)
        {
            Add(item, place, reading);
            if (item.Contents is { } bag) Add(bag, place, reading);
        }
    }

    void Add(ItemInstance item, Place place, int reading) => Add(item.Name.Length > 0 ? item.Name : RecordName(item.Record), item.Quantity, place, reading);

    void Add(string name, int count, Place place, int reading)
    {
        if (name.Length == 0 || count <= 0) return;
        if (!_items.TryGetValue(name, out var item)) _items[name] = item = new Building();
        item.Total += count;
        // Another stack in the place read last: add to it instead of listing the place twice
        if (item.Read == reading) item.Places[^1] = item.Places[^1] with { Count = item.Places[^1].Count + count };
        else item.Places.Add(place with { Count = count });
        item.Read = reading;
    }

    (string Name, string Lower, string[] Words) Name(string name)
    {
        if (!_names.TryGetValue(name, out var ready))
            _names[name] = ready = (name, string.Join(' ', Search.Words(name)), Search.Words(name));
        return ready;
    }

    string RecordName(string record) => population?.Data?.Db.Find(record)?.Name ?? "";

    // For testing without the game's window: MEITOU_FINDER_TEST=<search>,<search> writes what the searches find, and how long it all took, to test.txt
    static readonly string[] TestSearches = Environment.GetEnvironmentVariable("MEITOU_FINDER_TEST")?.Split(',') ?? [];
    bool _tested;

    void Test(World world)
    {
        if (TestSearches.Length == 0 || _tested || world.Tick % 100 != 50) return;
        _tested = true;
        using var log = new StreamWriter(Path.Combine(folder, "test.txt"));
        double Ms(int times, Action run)
        {
            for (int i = 0; i < 50; i++) run();
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < times; i++) run();
            return Stopwatch.GetElapsedTime(start).TotalMilliseconds / times;
        }
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        Make(world);
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        var index = Published;
        log.WriteLine($"list: {Ms(200, () => Make(world)):0.000} ms, first {bytes / 1024} KB; {index.Entries.Count} items in {index.Entries.Sum(e => e.Places.Count)} places");
        foreach (string search in TestSearches)
        {
            var found = Search.Find(index, search);
            log.WriteLine($"\"{search}\" {Ms(200, () => Search.Find(index, search)):0.0000} ms: {string.Join(" | ", found.Take(6).Select(e => $"{e.Name} x{e.Total}"))}");
            if (found.Count > 0)
                foreach (var p in found[0].Places.Take(5)) log.WriteLine($"    {p.Count} in {p.Name} ({p.Kind}) at {p.Position.X:0},{p.Position.Z:0}");
        }
        Published = ItemIndex.Empty;
    }
}
