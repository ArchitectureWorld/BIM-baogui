using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Hifc.Reference;

namespace Hifc.Revit.Management
{
    internal static class StiltInstanceParameters
    {
        internal const string HideAction = "迁移空值隐藏";
        internal static readonly string[] Sources = CaseExportPolicy.PropertiesForSlot(StiltFloorType.Slot, PlatformRules.ProfileId)
            .Where(p => p.Binding == "实例" && p.PropertySet == "Pset_架空信息属性集" && p.SourceParameter.StartsWith("架空", StringComparison.Ordinal))
            .Select(p => p.SourceParameter).Distinct().ToArray();

        internal sealed class Inspection
        {
            internal SharedParameterElement Parameter;
            internal Category Category;
            internal Dictionary<string, string> Values = new Dictionary<string, string>(StringComparer.Ordinal);
            internal string Notice;
            internal bool CanMigrate => Parameter != null && Category != null && Notice == null;
        }

        internal static Inspection Inspect(Document doc, string source)
        {
            var plan = new Inspection();
            var parameter = SharedParameterElement.Lookup(doc, ReferencePolicy.SourceGuid(source));
            if (parameter == null || parameter.ShouldHideWhenNoValue()) return plan;
            plan.Parameter = parameter;
            var definition = parameter.GetDefinition();
            var binding = doc.ParameterBindings.get_Item(definition) as InstanceBinding;
            var categories = binding?.Categories.Cast<Category>().ToArray();
            if (definition.Name != source || definition.ParameterType != ParameterType.Text || definition.VariesAcrossGroups ||
                categories?.Length != 1 || categories[0].Id.IntegerValue != (int)BuiltInCategory.OST_Floors)
            {
                plan.Notice = "旧定义的来源、绑定范围或模型组设置需要人工核对";
                return plan;
            }
            plan.Category = categories[0];
            var references = new List<string>();
            foreach (var schedule in new FilteredElementCollector(doc).OfClass(typeof(ViewSchedule)).Cast<ViewSchedule>())
            {
                var definitions = new[] { schedule.Definition, schedule.Definition.HasEmbeddedSchedule ? schedule.Definition.EmbeddedDefinition : null };
                if (definitions.Any(d => d != null && d.GetFieldOrder().Any(id => d.GetField(id).ParameterId == parameter.Id)))
                    references.Add("明细表 " + schedule.Name);
            }
            foreach (var filter in new FilteredElementCollector(doc).OfClass(typeof(ParameterFilterElement)).Cast<ParameterFilterElement>())
                if (filter.GetElementFilterParameters().Contains(parameter.Id)) references.Add("视图过滤器 " + filter.Name);

            var floors = BooleanParameterService.Owners(doc, categories, false);
            var floorIds = new HashSet<ElementId>(floors.Select(floor => floor.Id));
            // A placed tag may refer to this shared GUID. Treat it as a dependency
            // even if its label cannot be resolved from the project document.
            if (new FilteredElementCollector(doc).OfClass(typeof(IndependentTag)).Cast<IndependentTag>()
                .Any(tag => floorIds.Contains(tag.TaggedLocalElementId))) references.Add("已放置的楼板标记");
            foreach (var floor in floors)
            {
                var matches = floor.GetParameters(source);
                if (matches.Count != 1 || matches[0].Id != parameter.Id || matches[0].IsReadOnly ||
                    matches[0].StorageType != StorageType.String || matches[0].GetAssociatedGlobalParameter() != ElementId.InvalidElementId)
                {
                    references.Add("构件 " + floor.Id.IntegerValue + " 的旧值来源或关联");
                    continue;
                }
                var value = matches[0].AsString();
                if (string.IsNullOrEmpty(value)) continue;
                if (floor.GroupId != ElementId.InvalidElementId) references.Add("模型组内的已填值 " + floor.Id.IntegerValue);
                plan.Values.Add(floor.UniqueId, value);
            }
            if (references.Count > 0) plan.Notice = "旧定义存在引用或受保护值（" + string.Join("、", references.Distinct()) + "）";
            return plan;
        }

        internal static object Fingerprint(Inspection plan) => new
        {
            Parameter = plan.Parameter?.Id.IntegerValue,
            Category = plan.Category?.Id.IntegerValue,
            Group = plan.Parameter?.GetDefinition().ParameterGroup,
            plan.Values,
            plan.Notice
        };

        internal static void Migrate(Document doc, string source, string directory)
        {
            var plan = Inspect(doc, source);
            if (!plan.CanMigrate) throw new InvalidOperationException("架空旧参数迁移条件已变化：" + source);
            var parameter = plan.Parameter;
            var definition = parameter.GetDefinition();
            var id = parameter.Id;
            var guid = parameter.GuidValue;
            var group = definition.ParameterGroup;
            var dependents = parameter.GetDependentElements(null).Where(dependent => dependent != id).Select(doc.GetElement)
                .Where(e => e != null && !(e.GetType() == typeof(Element) && e.Category == null && string.IsNullOrEmpty(e.Name)))
                .Select(e => e.Id).ToArray();
            if (!doc.ParameterBindings.Remove(definition))
                throw new InvalidOperationException("无法解绑旧架空参数：" + source);
            doc.Regenerate();
            if (dependents.Any(dependent => doc.GetElement(dependent) == null) || doc.Delete(id).Any(deleted => deleted != id))
                throw new InvalidOperationException("旧架空参数仍存在依赖，已停止替换：" + source);
            doc.Regenerate();
            var categories = new[] { plan.Category };
            var owners = BooleanParameterService.Owners(doc, categories, false);
            RevitMappingService.EnsureDefinitionsWithCategories(doc, owners,
                new[] { new ParameterDefinition { Name = source, Guid = guid, Group = group } }, directory, false, categories);
            doc.Regenerate();
            if (SharedParameterElement.Lookup(doc, guid)?.ShouldHideWhenNoValue() != true)
                throw new InvalidOperationException("旧架空参数的空值隐藏设置未生效：" + source);
            foreach (var owner in owners)
            {
                var target = owner.get_Parameter(guid);
                if (target == null) throw new InvalidOperationException("迁移后缺少架空参数：" + source);
                if (plan.Values.TryGetValue(owner.UniqueId, out var value))
                {
                    if (!target.Set(value) || target.AsString() != value)
                        throw new InvalidOperationException("架空旧值回读不一致：" + source);
                }
                else if (target.HasValue && !target.ClearValue())
                    throw new InvalidOperationException("架空空值回读不一致：" + source);
            }
        }
    }
}
