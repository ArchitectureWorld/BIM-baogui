using System;
using System.Linq;

namespace Hifc.Reference
{
    public static class ControlLinePolicy
    {
        public const string PropertySet = "Pset_规划控制线信息属性集";
        public const string NetLandLabel = "净用地控制红线";
        public const string TotalLandType = "总用地控制红线";
        static bool NetLandName(string value) => new[] { "用地红线", "净用地规划控制红线", NetLandLabel }
            .Contains(value?.Trim(), StringComparer.Ordinal);
        static bool LandControlName(string value) => NetLandName(value) || value?.Trim() == TotalLandType ||
            value?.Trim() == "总用地红线";
        static bool IsLandControlLine(string name, string elementName, string typeName)
            => string.IsNullOrWhiteSpace(name) ? LandControlName(elementName) || LandControlName(typeName) : LandControlName(name);

        public static string TypeForExport(string value, string name, string elementName, string typeName)
            => value?.Trim() == "红线" && IsLandControlLine(name, elementName, typeName) ? TotalLandType : value;

        internal static bool IsLegacyTypeCorrection(FieldCheck field) => field?.PropertySet == PropertySet &&
            field.Property == "红线类型" && field.Value?.Trim() == "红线" && field.RequiredValue == TotalLandType &&
            field.SuggestedValue == TotalLandType && (field.State == "有效" || field.State == "值非法");

        // A net-land name is evidence only after the carrier has been assigned
        // the planning-control property group. Do not reclassify net-land slabs
        // or apply this label to road/building control lines.
        public static void Populate(ModelElementCheck row)
        {
            var fields = row.Fields.Where(f => f.PropertySet == PropertySet &&
                (f.Property == "名称" || f.Property == "红线类型")).ToArray();
            if (fields.Length == 0) return;
            var name = fields.FirstOrDefault(field => field.Property == "名称");
            var landControl = name?.State != "有歧义" && IsLandControlLine(name?.Value, row.Name, row.TypeName);
            foreach (var field in fields)
            {
                if (PlatformRules.IsActive(field.RuleProfileId))
                {
                    if (!landControl) continue;
                    field.RequiredValue = null;
                    field.AllowedEmpty = !PlatformRules.RequiredFields(PropertySet).Contains(field.Property);
                    field.SuggestedValue = null;
                    field.SuggestionReason = null;
                    var missing = string.IsNullOrWhiteSpace(field.Value) && (field.State == "缺参数" || field.State == "未填写");
                    if (field.Property == "名称" && missing)
                    {
                        field.SuggestedValue = row.Name?.Trim() == TotalLandType ? TotalLandType : NetLandLabel;
                        field.SuggestionReason = "已确认用地控制红线载体的名称，可人工调整";
                    }
                    if (field.Property != "红线类型") continue;
                    var legacy = field.Value?.Trim() == "红线" && (field.State == "有效" || field.State == "值非法");
                    if (missing || legacy || field.Value == TotalLandType) field.RequiredValue = TotalLandType;
                    if (missing || legacy)
                    {
                        field.SuggestedValue = TotalLandType;
                        field.SuggestionReason = legacy ? "旧类型“红线”按当前口径修正为“总用地控制红线”"
                            : "已确认用地控制红线采用“总用地控制红线”类型";
                    }
                    continue;
                }
                if (!(NetLandName(row.Name) || NetLandName(row.TypeName) ||
                    fields.Any(f => NetLandName(f.Value) || f.RequiredValue == NetLandLabel))) continue;
                field.RequiredValue = NetLandLabel;
                field.AllowedEmpty = false;
                if (!field.RequiresRuleWrite || !(field.State == "缺参数" || field.State == "未填写" ||
                    field.State == "有效" || field.State == "值非法")) continue;
                field.SuggestedValue = NetLandLabel;
                field.SuggestionReason = "已确认净用地控制红线规则：名称和红线类型统一填写“" + NetLandLabel + "”"
                    + (string.IsNullOrWhiteSpace(field.Value) ? "" : "；当前值“" + field.Value + "”将在写入时修正");
            }
        }
    }
}
