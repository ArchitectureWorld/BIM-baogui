using System;
using System.Globalization;

namespace Hifc.Reference
{
    internal static class ReportingWorkbookInputRules
    {
        internal static readonly string[] BuildingReviewAreas = { "计容面积", "不计容面积" };

        internal static bool IsNumeric(string type) => type == "Integer" || type == "Real";

        internal static bool IsNonNegative(string field, string type)
        {
            field = field ?? "";
            if (type == "Real") return field.EndsWith("面积", StringComparison.Ordinal);
            return type == "Integer" && CountUnits(field).Length > 1;
        }

        internal static string NormalizeNumber(string field, string type, ref string value)
        {
            if (!decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                return type == "Integer" ? "请填写整数" : "请填写一个数值，可含小数";
            if (type == "Integer" && (number != decimal.Truncate(number) || number < int.MinValue || number > int.MaxValue))
                return "请填写整数，数值须在整数范围内";
            if (IsNonNegative(field, type) && number < 0)
                return type == "Integer" ? "请填写非负整数" : "请填写非负数值，可含小数";
            value = number.ToString("G29", CultureInfo.InvariantCulture);
            return null;
        }

        internal static string[] CountUnits(string field)
        {
            field = field ?? "";
            if (field.Contains("人数")) return new[] { "", "人" };
            if (field.Contains("层数")) return new[] { "", "层" };
            if (field.Contains("户数")) return new[] { "", "户" };
            if (field.Contains("车位")) return new[] { "", "个", "位" };
            if (field.Contains("栋数") || field.Contains("幢数")) return new[] { "", "栋", "幢" };
            if (field.EndsWith("个数", StringComparison.Ordinal) || field.EndsWith("数量", StringComparison.Ordinal)) return new[] { "", "个" };
            return new[] { "" };
        }
    }
}
