using Dalamud.Game.Command;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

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
    [PluginService] private static IContextMenu ContextMenu { get; set; } = null!;
    [PluginService] private static IChatGui Chat { get; set; } = null!;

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
        Interface.UiBuilder.Draw += Draw;
        Interface.UiBuilder.OpenMainUi += Open;
        Interface.UiBuilder.OpenConfigUi += Open;
        ContextMenu.OnMenuOpened += AddRosterEntry;
        Framework.Update += Update;
    }

    private void Open() => roster.IsOpen = true;

    private void Update(IFramework framework) => game.Update(roster.IsOpen);

    private void Draw()
    {
        roster.SaveEquipment();
        windows.Draw();
    }

    private void AddRosterEntry(IMenuOpenedArgs args)
    {
        if (!ClientState.IsLoggedIn || args.Target is not MenuTargetDefault target)
            return;
        var source = GetSocialSource(args);
        if (source is null)
            return;
        var owner = Player.ContentId;
        var member = game.ResolveSocialMember((int)source.Value, target.TargetContentId,
            target.TargetName, target.TargetHomeWorld.RowId);
        if (owner == 0 || member is null || member.ContentId == owner)
            return;

        var alreadyAdded = roster.Contains(owner, member.ContentId);
        args.AddMenuItem(new MenuItem
        {
            Name = alreadyAdded ? "已在固定队" : "添加到固定队",
            IsEnabled = !alreadyAdded,
            OnClicked = _ =>
            {
                if (ClientState.IsLoggedIn && Player.ContentId == owner && roster.TryAddMember(owner, member))
                    Chat.Print($"[固定队] 已添加 {member.Name}。");
            }
        });
    }

    private static unsafe SocialSource? GetSocialSource(IMenuOpenedArgs args)
    {
        switch (args.AddonName?.ToUpperInvariant())
        {
            case "FRIENDLIST": return SocialSource.Friends;
            case "LINKSHELL": return SocialSource.Linkshell;
            case "CROSSWORLDLINKSHELL": return SocialSource.CrossWorldLinkshell;
        }

        var module = AgentModule.Instance();
        if (module == null)
            return null;
        (AgentId Id, SocialSource Source)[] agents =
        [
            (AgentId.Friendlist, SocialSource.Friends),
            (AgentId.Linkshell, SocialSource.Linkshell),
            (AgentId.CrossWorldLinkShell, SocialSource.CrossWorldLinkshell)
        ];
        foreach (var (id, source) in agents)
        {
            var agent = (nint)module->GetAgentByInternalId(id);
            if (agent != 0 && (args.AgentPtr == agent || args.EventInterfaces.Contains(agent)))
                return source;
        }
        return null;
    }

    public void Dispose()
    {
        Framework.Update -= Update;
        ContextMenu.OnMenuOpened -= AddRosterEntry;
        Interface.UiBuilder.Draw -= Draw;
        Interface.UiBuilder.OpenMainUi -= Open;
        Interface.UiBuilder.OpenConfigUi -= Open;
        Commands.RemoveHandler("/static");
        roster.SaveEquipment();
        windows.RemoveAllWindows();
    }
}
