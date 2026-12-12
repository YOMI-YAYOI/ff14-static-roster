using Dalamud.Bindings.ImGui;

namespace StaticRoster;

internal sealed partial class RosterWindow
{
    private enum FoodMode { None, SameAsCurrent, Workbook, Selected }

    private readonly record struct FoodChoice(FoodMode Mode, uint ItemId = 0, bool HighQuality = true);

    private FoodChoice currentFoodChoice;
    private FoodChoice referenceFoodChoice = new(FoodMode.SameAsCurrent);
    private string foodSearch = "";

    private RaidFood? GetRaidFood(uint id) => id != 0 ? gear.RaidFoods().GetValueOrDefault(id) : null;

    private (RaidFood? Food, bool HighQuality) ResolveFood(FoodChoice choice, RaidFood? workbookFood) => choice.Mode switch
    {
        FoodMode.Selected => (GetRaidFood(choice.ItemId), choice.HighQuality),
        FoodMode.Workbook => (workbookFood, true),
        FoodMode.SameAsCurrent => (GetRaidFood(currentFoodChoice.ItemId), currentFoodChoice.HighQuality),
        _ => (null, false),
    };

    private void DrawFoodPicker(string label, ref FoodChoice choice, RaidFood? workbookFood, bool isReference)
    {
        var (food, hq) = ResolveFood(choice, workbookFood);
        string Describe(RaidFood value) => value.HighQuality is null || !hq ? value.Name : $"{value.Name} HQ";
        var preview = choice.Mode switch
        {
            FoodMode.SameAsCurrent => food is null ? "同当前 · 无食物" : $"同当前 · {Describe(food)}",
            FoodMode.Workbook => food is null ? "Excel · 无食物记录" : $"Excel · {Describe(food)}",
            _ => food is null ? "不吃食物" : Describe(food),
        };

        ImGui.PushID(label);
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X * 0.60f);
        if (ImGui.BeginCombo(label, preview))
        {
            if (ImGui.Selectable("不吃食物", choice.Mode == FoodMode.None))
                choice = default;
            if (isReference && ImGui.Selectable("同当前食物", choice.Mode == FoodMode.SameAsCurrent))
                choice = new(FoodMode.SameAsCurrent);
            if (workbookFood is { } original && ImGui.Selectable($"Excel 原方案 · {original.Name}", choice.Mode == FoodMode.Workbook))
                choice = new(FoodMode.Workbook);

            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##SearchFood", "搜索国服食物名或物品 ID", ref foodSearch, 120);
            var query = foodSearch.Trim();
            var options = gear.RaidFoods().Values.Where(entry =>
                entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || entry.Id.ToString() == query).Take(40).ToArray();
            if (options.Length == 0)
                ImGui.TextDisabled("没有找到这个食物");
            foreach (var option in options)
            {
                if (ImGui.Selectable($"{option.Name} · {option.ItemLevel}##{option.Id}",
                    choice.Mode == FoodMode.Selected && choice.ItemId == option.Id))
                    choice = new(FoodMode.Selected, option.Id, option.HighQuality is not null);
            }
            ImGui.EndCombo();
        }

        if (choice.Mode == FoodMode.Selected && GetRaidFood(choice.ItemId)?.HighQuality is not null)
        {
            ImGui.SameLine();
            var highQuality = choice.HighQuality;
            if (ImGui.Checkbox("HQ", ref highQuality))
                choice = choice with { HighQuality = highQuality };
        }
        ImGui.PopID();
    }
}
