using System;
using System.Linq;
using Hifc.Reference;

namespace Hifc.Revit.Management
{
    internal static class AreaValueHint
    {
        internal const string Text = "该数值可手动修改并被平台读取";
        internal static string For(string property, string rawType, bool editable)
            => editable && rawType == "Real" && property?.EndsWith("面积", StringComparison.Ordinal) == true ? Text : "";
    }
    internal static class RuleInputOptions
    {
        internal static bool IsParentFunction(string property) => ClassificationInputs.IsParent(property);
        internal static bool IsChildFunction(string property) => ClassificationInputs.IsChild(property);
        internal static string[] Choices(string profileId, string propertySet, string property, string parentFunction = null)
            => FieldInputOptions.Choices(profileId,propertySet,property,parentFunction);
        internal static string ValueHint(string profileId, string propertySet, string property, string value, string parentFunction = null)
        {
            if(ClassificationInputs.Supports(propertySet,property))
            {
                var hint=string.IsNullOrWhiteSpace(value)?PlatformInputReview.DefaultHint(profileId,propertySet,property,value,parentFunction):ClassificationInputs.Hint(propertySet,property,value,parentFunction);
                return !PlatformRules.IsActive(profileId)&&!string.IsNullOrEmpty(hint)?"平台识别待验证。"+hint:hint;
            }
            if (!PlatformRules.IsActive(profileId)) return "";
            if (string.IsNullOrWhiteSpace(value)) return PlatformInputReview.DefaultHint(profileId,propertySet,property,value,parentFunction);
            if (IsChildFunction(property) && string.IsNullOrWhiteSpace(parentFunction))
                return "请先核对主功能；子功能按主功能提供选项，现有值保留。";
            var error = PlatformRules.ValueError(propertySet, property, value, parentFunction);
            return string.IsNullOrEmpty(error) ? "" : "当前规则需核对：" + error;
        }
        internal static string Scope(string stage) => stage == "报规"
            ? PlatformRules.Title + "。按当前模型实际适用的类目和计算输入核对。"
            : "请确认当前模型的报规阶段。";
    }
    internal sealed class ModelSnapshot
    {
        public string Scope { get; set; } = "全项目";
        public string DocumentKey { get; set; }
        public string Title { get; set; }
        public string Stage { get; set; }
        public string RequestedKind { get; set; }
        public string ModelKind { get; set; }
        public string[] DetectionEvidence { get; set; } = new string[0];
        public bool Complete { get; set; }
        public string ScanId { get; set; }
        public string CompletedUtc { get; set; }
        public PlanningSettings Planning { get; set; } = new PlanningSettings();
        public UndergroundSettings Underground { get; set; }
        public string[] CalculationIssues { get; set; } = new string[0];
        public ModelElementCheck[] Elements { get; set; } = new ModelElementCheck[0];
    }
    internal sealed class EditRequest
    {
        public string Kind { get; set; }
        public int[] Ids { get; set; }
        public string Slot { get; set; }
        public string Source { get; set; }
        public string Value { get; set; }
        public string ValueUnit { get; set; }
        public string[] WorkbookImportKeys { get; set; }
        public string PropertySet { get; set; }
        public string Binding { get; set; }
        public EditBaseline[] Baselines { get; set; } = new EditBaseline[0];
    }
    internal sealed class EditBaseline
    {
        public int ElementId { get; set; }
        public string ElementUniqueId { get; set; }
        public string OwnerUniqueId { get; set; }
        public string Value { get; set; }
        public string State { get; set; }
        public string SourceSignature { get; set; }
    }
    internal sealed class EditChange
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string Source { get; set; }
        public string OldValue { get; set; }
        public string NewValue { get; set; }
        public string ExpectedRaw { get; set; }
        public string OwnerUniqueId { get; set; }
        public string Action { get; set; }
        public string Binding { get; set; }
        public string Detail { get; set; }
        public StiltFloorTypeChange TypeChange { get; set; }
    }
    internal sealed class StiltFloorTypeChange
    {
        public string Origin { get; set; }
        public string BaseName { get; set; }
        public string Slot { get; set; }
        public string TargetName { get; set; }
        public string TargetId { get; set; }
        public string SourceType { get; set; }
        public string Construction { get; set; }
    }
    internal sealed class EditPreview
    {
        public string DocumentKey { get; set; }
        public string SnapshotHash { get; set; }
        public string AreaSyncFingerprint { get; set; }
        public EditRequest Request { get; set; }
        public EditChange[] Changes { get; set; }
        public string[] Conflicts { get; set; } = new string[0];
        public string[] Notices { get; set; } = new string[0];
        public string ScanId { get; set; }
        public ModelElementCheck[] ProposedElements { get; set; } = new ModelElementCheck[0];
    }
    internal interface IManagerSession
    {
        void Scan();
        void PrepareAll();
        void Cancel();
        void Locate(int[] ids);
        void Preview(EditRequest request);
        void Apply(EditPreview preview);
        void Write(EditRequest[] requests);
        void ExportProject(string path);
        void Close();
    }
}
