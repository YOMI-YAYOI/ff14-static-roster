using Dalamud.Bindings.ImGui;

namespace StaticRoster;

internal sealed partial class RosterWindow
{
    private void DrawPartyCheck(GameView view, IReadOnlyList<RosterMember> members)
    {
        var scan = view.GearScan;
        if (scan is { Running: true })
        {
            if (ImGui.Button("停止检查"))
                game.CancelPartyGear(owner);
        }
        else if (ImGui.Button("检查已入队成员"))
        {
            game.CheckPartyGear(owner, members.ToArray());
        }

        if (scan is null)
            return;
        if (scan.Results.Length == 0)
        {
            ImGui.SameLine();
            ImGui.TextDisabled("当前队伍里暂无其他固定队员");
            return;
        }

        var recorded = scan.Results.Count(result => result.Status == GearScanStatus.Recorded);
        var unavailable = scan.Results.Count(result => result.Status == GearScanStatus.Unavailable);
        var title = $"检查结果 · 已记录 {recorded}/{scan.Results.Length}";
        if (unavailable > 0)
            title += $" · 未读到 {unavailable}";
        if (scan.Running)
            title += " · 进行中";
        if (!ImGui.TreeNode($"{title}###PartyGearCheckResults"))
            return;

        foreach (var result in scan.Results)
        {
            var state = result.Status switch
            {
                GearScanStatus.Queued => "等待",
                GearScanStatus.Reading => "正在读取",
                GearScanStatus.Recorded => $"已记录 · {gear.JobName(result.Capture!.JobId)}",
                GearScanStatus.Cancelled => "已停止",
                _ => result.Issue ?? "未读到装备",
            };
            ImGui.TextUnformatted($"{result.Member.Name} · {state}");
        }
        ImGui.TreePop();
    }
}
