using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace StaticRoster;

public sealed record RaidTacticsCard(string Phase = "", string Goal = "", string Links = "", string Positions = "",
    string Mitigation = "", string Notes = "")
{
    private IEnumerable<(string Label, string Value)> Sections()
    {
        yield return ("当前阶段", Phase);
        yield return ("本次目标", Goal);
        yield return ("攻略链接", Links);
        yield return ("站位分工", Positions);
        yield return ("减伤安排", Mitigation);
        yield return ("卡点与复盘", Notes);
    }

    internal bool IsEmpty() => Sections().All(section => string.IsNullOrWhiteSpace(section.Value));

    internal string ToChatText(string dutyName)
    {
        var sections = Sections().Where(section => !string.IsNullOrWhiteSpace(section.Value))
            .Select(section => $"【{section.Label}】\n{section.Value.Trim()}");
        return string.Join("\n\n", new[] { $"【固定队 · {dutyName}】" }.Concat(sections));
    }
}

internal sealed partial class RosterWindow
{
    private static readonly RaidTacticsCard EmptyCard = new();
    private readonly Dictionary<(ulong Owner, uint Duty), RaidTacticsCard> tacticsDrafts = [];
    private RaidDuty[]? savageDuties;
    private bool tacticsUltimate;
    private uint tacticsSavageId = 1069;
    private uint tacticsUltimateId = 788;
    private (ulong Owner, uint Duty) lastCopiedCard;

    private void DrawTactics()
    {
        if (ImGui.RadioButton("零式", !tacticsUltimate))
            tacticsUltimate = false;
        ImGui.SameLine();
        if (ImGui.RadioButton("绝本", tacticsUltimate))
            tacticsUltimate = true;
        var duties = tacticsUltimate ? (ultimateDuties ??= gear.RaidDuties()) : (savageDuties ??= gear.RaidDuties(true));
        if (duties.Length == 0)
        {
            ImGui.TextDisabled("客户端暂无此类副本记录。");
            return;
        }

        var duty = DrawDutyPicker("副本", duties, tacticsUltimate ? tacticsUltimateId : tacticsSavageId);
        if (tacticsUltimate)
            tacticsUltimateId = duty.Id;
        else
            tacticsSavageId = duty.Id;

        var key = (owner, duty.Id);
        var cards = config.RaidTactics.GetValueOrDefault(owner);
        var saved = cards?.GetValueOrDefault(duty.Id) ?? EmptyCard;
        var draft = tacticsDrafts.GetValueOrDefault(key, saved);
        ImGui.PushID(duty.Id.ToString());
        var edited = DrawTacticsFields(draft);
        if (edited != draft)
        {
            tacticsDrafts[key] = edited;
            lastCopiedCard = default;
        }
        var changed = edited != saved;
        if (!changed)
            tacticsDrafts.Remove(key);

        ImGui.BeginDisabled(!changed);
        if (ImGui.Button("保存卡片"))
        {
            if (cards is null)
                config.RaidTactics[owner] = cards = [];
            if (edited.IsEmpty())
                cards.Remove(duty.Id);
            else
                cards[duty.Id] = edited;
            tacticsDrafts.Remove(key);
            save();
            changed = false;
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(edited.IsEmpty());
        if (ImGui.Button("复制群聊文本"))
        {
            ImGui.SetClipboardText(edited.ToChatText(duty.Name));
            lastCopiedCard = key;
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (changed)
            ImGui.TextColored(Warn, lastCopiedCard == key ? "草稿已复制 · 待保存" : "有未保存编辑");
        else if (lastCopiedCard == key)
            ImGui.TextColored(Good, "已复制");
        else if (!edited.IsEmpty())
            ImGui.TextDisabled("已保存");
        ImGui.PopID();
    }

    private static RaidTacticsCard DrawTacticsFields(RaidTacticsCard draft)
    {
        var columns = ImGui.GetContentRegionAvail().X >= ImGui.GetFontSize() * 45 &&
            ImGui.BeginTable("TacticsLayout", 2, ImGuiTableFlags.BordersInnerV);
        if (columns)
        {
            ImGui.TableSetupColumn("进度", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("打法", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableNextColumn();
        }

        var phase = draft.Phase;
        ImGui.TextUnformatted("当前阶段");
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##Phase", "例如 P3 转场", ref phase, 160);
        var goal = TacticsText("本次目标", draft.Goal, 1024);
        var notes = TacticsText("卡点与复盘", draft.Notes, 4096);
        if (columns)
            ImGui.TableNextColumn();

        var links = TacticsText("攻略链接（每行一条）", draft.Links, 4096);
        var positions = TacticsText("站位分工", draft.Positions, 4096);
        var mitigation = TacticsText("减伤安排", draft.Mitigation, 4096);
        if (columns)
            ImGui.EndTable();

        return new(phase, goal, links, positions, mitigation, notes);
    }

    private static string TacticsText(string label, string value, int maxLength)
    {
        ImGui.TextUnformatted(label);
        ImGui.InputTextMultiline($"##{label}", ref value, maxLength, new Vector2(-1, ImGui.GetTextLineHeightWithSpacing() * 3));
        return value;
    }
}
