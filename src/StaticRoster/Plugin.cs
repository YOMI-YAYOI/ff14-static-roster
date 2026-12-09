using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace StaticRoster;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] private static IDalamudPluginInterface Interface { get; set; } = null!;
    [PluginService] private static ICommandManager Commands { get; set; } = null!;
    [PluginService] private static IFramework Framework { get; set; } = null!;
    [PluginService] private static IClientState ClientState { get; set; } = null!;
    [PluginService] private static IPlayerState Player { get; set; } = null!;
    [PluginService] private static IPartyList Party { get; set; } = null!;
    [PluginService] private static IObjectTable Objects { get; set; } = null!;
    [PluginService] private static IDataManager Data { get; set; } = null!;
    [PluginService] private static IPluginLog Log { get; set; } = null!;

    private readonly WindowSystem windows = new(nameof(StaticRoster));
    private readonly RosterWindow roster;
    private readonly GameRoster game;

    public Plugin()
    {
        var config = Interface.GetPluginConfig() as RosterConfig ?? new RosterConfig();
        game = new GameRoster(ClientState, Player, Party, Objects, Log);
        var equipment = new GearPlans(Interface.AssemblyLocation.DirectoryName!, Data, Log);
        roster = new RosterWindow(config, game, equipment, () => Interface.SavePluginConfig(config));
        windows.AddWindow(roster);
        Commands.AddHandler("/static", new CommandInfo((_, _) => roster.Toggle()) { HelpMessage = "打开固定队面板" });
        Interface.UiBuilder.Draw += windows.Draw;
        Interface.UiBuilder.OpenMainUi += Open;
        Interface.UiBuilder.OpenConfigUi += Open;
        Framework.Update += Update;
    }

    private void Open() => roster.IsOpen = true;

    private void Update(IFramework framework) => game.Update(roster.IsOpen);

    public void Dispose()
    {
        Framework.Update -= Update;
        Interface.UiBuilder.Draw -= windows.Draw;
        Interface.UiBuilder.OpenMainUi -= Open;
        Interface.UiBuilder.OpenConfigUi -= Open;
        Commands.RemoveHandler("/static");
        windows.RemoveAllWindows();
    }
}
