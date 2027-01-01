using Meitou.Game.Host.Input;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Population;

namespace ItemFinder;

// Item finder: press G, type a name, and everything that holds the item is outlined with how many are there
public sealed class ItemFinderMod : IMod
{
    public void Initialize(ModContext context)
    {
        Look.Warm();
        context.RegisterCommand("itemfinder.refresh", new RefreshCodec());
        context.RegisterSnapshotExtra("itemfinder.view", new SharedCodec<ItemIndex>());
        context.AddSystem("itemfinder", build =>
        {
            var population = build.Find<PopulationSystem>();
            return new IndexClans(() => new IndexSystem(population, context.Folder));
        }, SystemAnchor.End);
        context.AddFrame(frame => IndexSystem.Receive(frame.Snapshot));
        var finder = new Finder(context);
        context.AddUi(finder);
        context.AddFrame(finder.Frame);
        FinderWindow.Register(context, finder);
        context.AddKeyAction("open", "Find an item", _ => finder.Toggle(), Binding.Of(Key.G));
    }
}
