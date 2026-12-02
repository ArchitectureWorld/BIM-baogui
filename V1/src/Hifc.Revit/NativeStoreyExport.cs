using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.IFC;
using Hifc.Reference;
using Revit.IFC.Export.Utility;

namespace Hifc.Revit
{
    internal static class NativeStoreyExport
    {
        internal sealed class Expected
        {
            internal string Name;
            internal string Guid;
            internal string GuidOverride;
            internal string[] Properties;
        }

        private static bool IsStory(Level level) => level.get_Parameter(BuiltInParameter.LEVEL_IS_BUILDING_STORY)?.AsInteger() == 1;

        internal static int[] ExcludeUnusedGroundDatums(Document doc, Element[] elements)
        {
            var levels = elements.OfType<Level>().ToArray();
            if (!levels.Any(IsStory)) return new int[0];
            var first = levels.Where(IsStory).Min(level => level.ProjectElevation);
            var confirmed = Management.PlatformContext.Settings(doc);
            var actualIds = confirmed.LevelsConfirmed ? confirmed.BuildingLevelUniqueIds ?? new string[0] : new string[0];
            var hosts = new HashSet<ElementId>(elements.Where(element => !(element is Level)).Select(element => element.LevelId));
            var candidates = levels.Where(level => !IsStory(level) && level.ProjectElevation < first - 1e-6
                && (level.Name.Trim() == "室外地坪" || level.Name.Trim() == "室外地坪标高")
                && !actualIds.Contains(level.UniqueId) && !hosts.Contains(level.Id)).ToArray();
            if (candidates.Length == 0) return new int[0];

            // A non-storey datum below the first real storey can claim its native
            // export handle. Probe only unused ground datums in the rollback scope.
            var sourceIds = new HashSet<ElementId>(elements.Select(element => element.Id));
            var physical = elements.Where(element => !(element is Level) && !(element is ProjectInfo)).ToArray();
            var before = PhysicalState(physical);
            var excluded = new List<int>();
            foreach (var level in candidates)
            {
                var id = level.Id;
                using (var probe = new SubTransaction(doc))
                {
                    if (probe.Start() != TransactionStatus.Started) throw new InvalidOperationException("无法启动辅助标高隔离。");
                    try
                    {
                        var removed = doc.Delete(id);
                        doc.Regenerate();
                        if (removed.Any(item => item != id && sourceIds.Contains(item)) ||
                            physical.Any(element => !element.IsValidObject) || before != PhysicalState(physical))
                            continue;
                        if (probe.Commit() != TransactionStatus.Committed)
                            throw new InvalidOperationException("辅助标高隔离未完成。");
                        excluded.Add(id.IntegerValue);
                    }
                    finally { if (probe.GetStatus() == TransactionStatus.Started) probe.RollBack(); }
                }
            }
            return excluded.ToArray();
        }

        private static string PhysicalState(Element[] elements)
        {
            return Evidence.Hash(string.Join("\n", elements.Select(element =>
            {
                var box = element.get_BoundingBox(null);
                return element.UniqueId + "|" + element.LevelId.IntegerValue + "|" + element.GetTypeId().IntegerValue
                    + "|" + box?.Min + "|" + box?.Max;
            })));
        }

        internal static Expected[] Capture(Document doc, Element[] mapped)
        {
            return mapped.OfType<Level>().Where(IsStory).Select(level => new Expected
            {
                Name = level.Name,
                Guid = ExporterIFCUtils.CreateAlternateGUID(level),
                GuidOverride = level.get_Parameter(BuiltInParameter.IFC_GUID)?.AsString(),
                Properties = RevitMappingService.Properties(doc, level)
                    .Where(property => property.PropertySet == FloorAreaPolicy.FloorSet
                        && !string.IsNullOrEmpty(level.get_Parameter(ReferencePolicy.BridgeGuid(property))?.AsString()))
                    .Select(property => property.Property).Distinct().ToArray()
            }).Where(item => item.Properties.Length > 0).ToArray();
        }

        internal static object Verify(string path, Expected[] expected)
        {
            var schema = Path.Combine(Path.GetDirectoryName(typeof(Document).Assembly.Location), "EDM", "IFC4_ADD2.exp");
            using (var modelOptions = new IFCFileModelOptions { SchemaName = "IFC4", SchemaFile = schema })
            using (var file = IFCFile.Create(modelOptions))
            using (var readOptions = new IFCFileReadOptions { FileName = path })
            {
                file.Read(readOptions);
                var storeys = file.GetInstances("IfcBuildingStorey", false)
                    .ToLookup(h => h.GetAttribute("GlobalId").AsString(), StringComparer.Ordinal);
                var checkedStoreys = new List<object>();
                foreach (var item in expected)
                {
                    var matches = storeys[item.Guid].Concat(item.GuidOverride == null || item.GuidOverride == item.Guid
                        ? Enumerable.Empty<IFCAnyHandle>() : storeys[item.GuidOverride]).ToArray();
                    if (matches.Length != 1)
                        throw new InvalidOperationException("生成的 IFC 中无法唯一定位楼层 " + item.Name + "，未发布 IFC。");
                    var sets = PropertySets(matches[0], FloorAreaPolicy.FloorSet).ToArray();
                    var fields = sets.Length == 1 ? Properties(sets[0]).ToArray() : new IFCAnyHandle[0];
                    var actual = new HashSet<string>(fields.Select(field => field.GetAttribute("Name").AsString()), StringComparer.Ordinal);
                    var missing = item.Properties.Where(property => !actual.Contains(property)).ToArray();
                    if (missing.Length > 0)
                        throw new InvalidOperationException("楼层 " + item.Name + " 的 IFC 楼层属性缺失：" + string.Join("、", missing) + "。未发布 IFC。");
                    checkedStoreys.Add(new { name = item.Name, guid = matches[0].GetAttribute("GlobalId").AsString(), properties = item.Properties });
                }
                var tech = file.GetInstances("IfcBuilding", false).SelectMany(building => PropertySets(building, "Pset_建筑技术信息属性集")).ToArray();
                int? reported = null;
                if (tech.Length == 1)
                {
                    var above = Count(tech[0], "地上建筑层数");
                    var below = Count(tech[0], "地下建筑层数");
                    if (above.HasValue && below.HasValue) reported = above + below;
                }
                return new { actual_storeys = storeys.Sum(group => group.Count()), reported_storeys = reported, verified = checkedStoreys.ToArray() };
            }
        }

        private static IEnumerable<IFCAnyHandle> PropertySets(IFCAnyHandle owner, string name)
        {
            var relations = owner.GetAttribute("IsDefinedBy")?.AsAggregate();
            if (relations == null) yield break;
            foreach (IFCData data in relations)
            {
                var relation = data.AsInstance();
                var definition = relation.GetAttribute("RelatingPropertyDefinition")?.AsInstance();
                if (definition != null && definition.IsSubTypeOf("IfcPropertySet") && definition.GetAttribute("Name").AsString() == name)
                    yield return definition;
            }
        }

        private static IEnumerable<IFCAnyHandle> Properties(IFCAnyHandle set)
        {
            foreach (IFCData data in set.GetAttribute("HasProperties").AsAggregate()) yield return data.AsInstance();
        }

        private static int? Count(IFCAnyHandle set, string name)
        {
            var item = Properties(set).FirstOrDefault(field => field.GetAttribute("Name").AsString() == name);
            if (item == null) return null;
            var data = item.GetAttribute("NominalValue");
            if (data.PrimitiveType == IFCDataPrimitiveType.Integer) return data.AsInteger();
            return data.PrimitiveType == IFCDataPrimitiveType.String &&
                int.TryParse(data.AsString(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : (int?)null;
        }
    }
}
