using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;

namespace Hifc.Revit.Management
{
    internal static class StiltFloorType
    {
        internal const string Slot = "架空";
        private static readonly Guid SchemaId = new Guid("12b949d9-289a-4ed4-8489-81d88b4c7952");

        private static Schema MarkerSchema()
        {
            var schema = Schema.Lookup(SchemaId);
            if (schema != null) return schema;
            var builder = new SchemaBuilder(SchemaId);
            builder.SetSchemaName("HifcCarrierTypeV1");
            builder.SetReadAccessLevel(AccessLevel.Public);
            builder.SetWriteAccessLevel(AccessLevel.Public);
            builder.AddSimpleField("Version", typeof(int));
            foreach (var name in new[] { "Slot", "Origin", "BaseName" }) builder.AddSimpleField(name, typeof(string));
            return builder.Finish();
        }

        private static StiltFloorTypeChange Marker(FloorType type)
        {
            var schema = Schema.Lookup(SchemaId);
            if (schema == null) return null;
            var entity = type.GetEntity(schema);
            if (!entity.IsValid()) return null;
            var slot = entity.Get<string>("Slot");
            var origin = entity.Get<string>("Origin");
            var name = entity.Get<string>("BaseName");
            if (entity.Get<int>("Version") != 1 || string.IsNullOrEmpty(slot) || string.IsNullOrEmpty(origin) || string.IsNullOrEmpty(name))
                throw new InvalidOperationException("楼板专用类型标识异常，请先核对类型。");
            return new StiltFloorTypeChange { Slot = slot, Origin = origin, BaseName = name };
        }

        internal sealed class Planner
        {
            private readonly Document doc;
            private FloorType[] types;
            private readonly Dictionary<ElementId, string> signatures = new Dictionary<ElementId, string>();
            private readonly Dictionary<string, StiltFloorTypeChange> targets = new Dictionary<string, StiltFloorTypeChange>();

            internal Planner(Document doc) { this.doc = doc; }
            private string Signature(FloorType type)
            {
                if (!signatures.TryGetValue(type.Id, out var hash)) signatures.Add(type.Id, hash = Construction(type));
                return hash;
            }

            internal StiltFloorTypeChange Plan(Floor floor, string slot)
            {
                var source = (FloorType)doc.GetElement(floor.GetTypeId());
                var marker = Marker(source);
                if (slot == marker?.Slot || (slot != Slot && marker?.Slot != Slot)) return null;
                if (floor.GroupId != ElementId.InvalidElementId)
                    throw new InvalidOperationException("组内楼板需在模型组编辑模式中换型。");
                var origin = marker?.Origin ?? source.UniqueId;
                var baseName = marker?.BaseName ?? source.Name;
                var construction = Signature(source);
                var key = Evidence.Hash(slot + "|" + origin + "|" + construction);
                if (!targets.TryGetValue(key, out var target))
                {
                    types = types ?? new FilteredElementCollector(doc).OfClass(typeof(FloorType)).Cast<FloorType>().ToArray();
                    // Return to the original type only if its construction is still identical.
                    var candidate = slot == Slot ? null : doc.GetElement(origin) as FloorType;
                    if (candidate == null || Signature(candidate) != construction || Marker(candidate)?.Slot == Slot)
                        candidate = types.FirstOrDefault(type => {
                            var status = Marker(type);
                            return status?.Slot == slot && status.Origin == origin && Signature(type) == construction;
                        });
                    var prefix = "报规_" + slot + "_" + baseName.Substring(0, Math.Min(baseName.Length, 150));
                    var occupied = new HashSet<string>(types.Select(type => type.Name).Concat(targets.Values.Select(p => p.TargetName)), StringComparer.OrdinalIgnoreCase);
                    var name = prefix;
                    for (var index = 1; occupied.Contains(name); index++)
                        name = prefix + "_" + key.Substring(0, 8) + (index == 1 ? "" : "_" + index);
                    target = new StiltFloorTypeChange { Slot = slot, Origin = origin, BaseName = baseName, TargetName = candidate?.Name ?? name,
                        TargetId = candidate?.UniqueId, Construction = construction };
                    targets.Add(key, target);
                }
                return new StiltFloorTypeChange { Slot = slot, Origin = origin, BaseName = baseName, TargetId = target.TargetId, TargetName = target.TargetName,
                    SourceType = source.UniqueId, Construction = construction };
            }
        }

        private static string Construction(FloorType type)
        {
            using (var structure = type.GetCompoundStructure())
            {
                var parameters = type.Parameters.Cast<Parameter>()
                    .Where(p => !p.IsReadOnly && p.Id.IntegerValue != (int)BuiltInParameter.SYMBOL_NAME_PARAM)
                    .OrderBy(p => p.Id.IntegerValue).Select(p => new { Id = p.Id.IntegerValue, Value = ReadValue(p) }).ToArray();
                var layers = structure?.GetLayers().Select(layer => new { layer.Width, layer.Function,
                    Material = layer.MaterialId.IntegerValue, Deck = layer.DeckProfileId.IntegerValue, layer.DeckEmbeddingType }).ToArray();
                return Evidence.Hash(Evidence.Json(new { type.IsFoundationSlab, parameters, layers, Variable = structure?.VariableLayerIndex,
                    Structural = structure?.StructuralMaterialIndex, Exterior = structure?.GetNumberOfShellLayers(ShellLayerType.Exterior),
                    Interior = structure?.GetNumberOfShellLayers(ShellLayerType.Interior) }));
            }
        }

        private static object ReadValue(Parameter parameter)
        {
            if (!parameter.HasValue) return null;
            switch (parameter.StorageType)
            {
                case StorageType.String: return parameter.AsString();
                case StorageType.Double: return parameter.AsDouble();
                case StorageType.Integer: return parameter.AsInteger();
                case StorageType.ElementId: return parameter.AsElementId().IntegerValue;
                default: return null;
            }
        }

        private static string Geometry(Floor floor) => Evidence.Json(new { floor.UniqueId, Level = floor.LevelId.IntegerValue,
            Offset = floor.get_Parameter(BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM)?.AsDouble(),
            Area = floor.get_Parameter(BuiltInParameter.HOST_AREA_COMPUTED)?.AsDouble(),
            Volume = floor.get_Parameter(BuiltInParameter.HOST_VOLUME_COMPUTED)?.AsDouble(),
            Outline = ModelGeometry.ProjectionKey(floor) });

        internal static object Fingerprint(Document doc, Floor floor, StiltFloorTypeChange change)
        {
            var source = (FloorType)doc.GetElement(floor.GetTypeId());
            var target = change.TargetId == null ? null : doc.GetElement(change.TargetId) as FloorType;
            return new { change, floor.GroupId.IntegerValue, Geometry = Geometry(floor), source.UniqueId, source.Name, Source = Construction(source),
                BusinessSlot = RevitMappingService.Slot(doc, floor),
                SourceMarker = Marker(source), Target = target == null ? null : Construction(target), TargetMarker = target == null ? null : Marker(target) };
        }

        internal static void Apply(Document doc, IEnumerable<EditChange> changes)
        {
            foreach (var group in changes.GroupBy(c => c.TypeChange.TargetId ?? c.TypeChange.TargetName))
            {
                var plan = group.First().TypeChange;
                var source = (FloorType)doc.GetElement(plan.SourceType);
                var target = plan.TargetId == null ? null : doc.GetElement(plan.TargetId) as FloorType;
                if (plan.TargetId == null)
                {
                    target = (FloorType)source.Duplicate(plan.TargetName);
                    var entity = new Entity(MarkerSchema());
                    entity.Set("Version", 1);
                    entity.Set("Origin", plan.Origin);
                    entity.Set("BaseName", plan.BaseName);
                    entity.Set("Slot", plan.Slot);
                    target.SetEntity(entity);
                }
                doc.Regenerate();
                if (target == null || Construction(target) != plan.Construction)
                    throw new InvalidOperationException("专用楼板类型的构造回读不一致，请重新预览。");
                foreach (var change in group)
                {
                    var floor = (Floor)doc.GetElement(change.OwnerUniqueId);
                    if (Construction((FloorType)doc.GetElement(floor.GetTypeId())) != plan.Construction || !floor.GetValidTypes().Contains(target.Id))
                        throw new InvalidOperationException("楼板构造已变更或不支持目标类型：" + change.Id);
                    var before = Geometry(floor);
                    var result = floor.ChangeTypeId(target.Id);
                    doc.Regenerate();
                    if ((result != ElementId.InvalidElementId && result != floor.Id) || floor.GetTypeId() != target.Id || Geometry(floor) != before)
                        throw new InvalidOperationException("楼板换型后标高或几何回读不一致：" + change.Id);
                }
            }
        }
    }
}
