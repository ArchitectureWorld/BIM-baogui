using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Web.Script.Serialization;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;

// Isolated fixture. It never opens a user project.
public sealed class StiltAssignmentHost
{
    const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    const string Stage = "报规";
    const string Kind = "单体建筑";
    const string Stilt = "架空";
    const string Area = "架空投影面积";
    const string Factor = "架空计容系数";
    static readonly string[] ScopedSources = { Area, Factor, "架空计算系数", "架空公建大类", "架空公建小类" };
    readonly Dictionary<string, bool> checks = new Dictionary<string, bool>();
    Assembly plugin;
    Assembly core;
    string run;

    public static string RunFixture(Application application, string pluginPath, string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        var fixture = new StiltAssignmentHost { run = outputDirectory, plugin = Assembly.LoadFile(pluginPath),
            core = Assembly.LoadFile(Path.Combine(Path.GetDirectoryName(pluginPath), "Hifc.Reference.Core.dll")) };
        ResolveEventHandler resolve = (sender, args) => args.Name == fixture.core.FullName ? fixture.core : null;
        AppDomain.CurrentDomain.AssemblyResolve += resolve;
        try { return fixture.Execute(application); }
        finally { AppDomain.CurrentDomain.AssemblyResolve -= resolve; }
    }

    string Execute(Application application)
    {
        Document doc = null;
        string error = null;
        try
        {
            doc = application.NewProjectDocument(UnitSystem.Metric);
            Static("Management.PlatformContext", "Set", doc, null);
            Static("Management.PlatformContext", "SetStage", doc, Stage);
            Static("Management.PlatformContext", "SetKind", doc, Kind);
            Run(doc);
        }
        catch (Exception ex)
        {
            while (ex is TargetInvocationException && ex.InnerException != null) ex = ex.InnerException;
            error = ex.ToString();
        }
        finally
        {
            doc?.Close(false);
        }
        var result = new JavaScriptSerializer().Serialize(new
            { passed = error == null && checks.Count > 0 && checks.Values.All(value => value), checks, error, version = plugin.GetName().Version.ToString() });
        File.WriteAllText(Path.Combine(run, "stilt-result.json"), result);
        return result;
    }

    void Run(Document doc)
    {
        FloorType original = null;
        Floor stilt = null, ordinary = null, existing = null;
        Guid legacyGuid = (Guid)core.GetType("Hifc.Reference.ReferencePolicy", true).GetMethod("SourceGuid").Invoke(null, new object[] { Area });
        InTransaction(doc, () =>
        {
            var level = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().First();
            original = new FilteredElementCollector(doc).OfClass(typeof(FloorType)).Cast<FloorType>().First(t => !t.IsFoundationSlab);
            stilt = CreateFloor(doc, original, level, 0);
            ordinary = CreateFloor(doc, original, level, 20);
            existing = CreateFloor(doc, original, level, 40);
            BindLegacy(doc, legacyGuid, stilt.Category);
            doc.Regenerate();
            existing.get_Parameter(legacyGuid).Set("9.29");
            ordinary.get_Parameter(legacyGuid).Set("");
        });
        var identity = stilt.UniqueId;
        var levelId = stilt.LevelId;
        var area = stilt.get_Parameter(BuiltInParameter.HOST_AREA_COMPUTED).AsDouble();
        var offset = stilt.get_Parameter(BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM).AsDouble();
        Assign(doc, stilt, Stilt);
        var target = doc.GetElement(stilt.GetTypeId()) as FloorType;
        checks["manual_selection_changes_only_confirmed_type"] = target.Id != original.Id && ordinary.GetTypeId() == original.Id && existing.GetTypeId() == original.Id;
        checks["type_and_model_geometry_preserved"] = stilt.UniqueId == identity && stilt.LevelId == levelId && target.GetCompoundStructure().GetWidth() == original.GetCompoundStructure().GetWidth()
            && stilt.get_Parameter(BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM).AsDouble() == offset
            && Math.Abs(stilt.get_Parameter(BuiltInParameter.HOST_AREA_COMPUTED).AsDouble() - area) < .0000001;
        checks["new_and_migrated_parameters_hide_when_empty"] = ScopedSources.All(name =>
            SharedParameterElement.Lookup(doc, ordinary.GetParameters(name).Single().GUID).ShouldHideWhenNoValue()
            && !ordinary.GetOrderedParameters().Any(p => p.Definition.Name == name));
        checks["same_guid_and_other_existing_value_preserved"] = existing.get_Parameter(legacyGuid)?.AsString() == "9.29";
        if (!checks.Values.All(value => value)) return;

        InTransaction(doc, () =>
        {
            stilt.GetParameters(Area).Single().Set("9.29");
            stilt.GetParameters("架空公建大类").Single().Set("其它设施");
            stilt.GetParameters("架空公建小类").Single().Set("机动车库");
            stilt.GetParameters("架空计算系数").Single().Set("1");
            stilt.GetParameters(Factor).Single().Set("0");
            existing.GetParameters("类目").Single().Set(Stilt);
        });
        checks["confirmed_explicit_zero_remains_visible"] = stilt.GetOrderedParameters().Any(p => p.Definition.Name == Factor && p.AsString() == "0");
        Assign(doc, stilt, Stilt);
        checks["repeat_manual_write_reuses_type"] = stilt.GetTypeId() == target.Id;

        var settings = Static("Management.PlatformContext", "Settings", doc);
        var scan = New("Management.CaseScanJob", doc, Stage, Kind, null, settings);
        while (!(bool)Get(scan, "Complete")) Call(scan, "ReadNext", doc, 1000);
        var snapshot = Call(scan, "Snapshot", doc);
        var noRequests = Array.CreateInstance(PluginType("Management.EditRequest"), 0);
        var preview = Static("Management.CaseEdits", "PreviewBatch", doc, snapshot, noRequests);
        Static("Management.CaseEdits", "Apply", doc, preview);
        checks["full_model_check_syncs_existing_confirmed_floor"] = existing.GetTypeId() == target.Id && ordinary.GetTypeId() == original.Id;

        Assign(doc, existing, "建筑区域");
        checks["reclassification_restores_type_and_hides_departing_values"] = existing.GetTypeId() == original.Id &&
            !existing.GetOrderedParameters().Any(p => p.Definition.Name.StartsWith(Stilt, StringComparison.Ordinal));
        var ifc = Path.Combine(run, "stilt.ifc");
        Static("NativeExportService", "Export", doc, new Element[] { stilt, ordinary, existing }, ifc);
        checks["fixture_ifc_written"] = File.Exists(ifc);
        File.WriteAllText(Path.Combine(run, "stilt-ids.json"), new JavaScriptSerializer().Serialize(new
        {
            stilt = stilt.Id.IntegerValue, ordinary = ordinary.Id.IntegerValue, reclassified = existing.Id.IntegerValue
        }));
        CheckReferencedLegacy(doc.Application, legacyGuid);
    }

    void CheckReferencedLegacy(Application application, Guid guid)
    {
        var doc = application.NewProjectDocument(UnitSystem.Metric);
        try
        {
            Static("Management.PlatformContext", "SetStage", doc, Stage);
            Static("Management.PlatformContext", "SetKind", doc, Kind);
            Floor floor = null;
            ViewSchedule schedule = null;
            ElementId sharedId = null;
            InTransaction(doc, () =>
            {
                var level = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().First();
                var type = new FilteredElementCollector(doc).OfClass(typeof(FloorType)).Cast<FloorType>().First(t => !t.IsFoundationSlab);
                floor = CreateFloor(doc, type, level, 0);
                BindLegacy(doc, guid, floor.Category);
                doc.Regenerate();
                sharedId = SharedParameterElement.Lookup(doc, guid).Id;
                schedule = ViewSchedule.CreateSchedule(doc, floor.Category.Id);
                var field = schedule.Definition.GetSchedulableFields().Single(f => f.ParameterId == sharedId);
                schedule.Definition.AddField(field);
            });
            var originalType = floor.GetTypeId();
            var preview = Assign(doc, floor, Stilt);
            var definition = SharedParameterElement.Lookup(doc, guid);
            checks["schedule_reference_protected_with_migration_notice"] = definition.Id == sharedId && !definition.ShouldHideWhenNoValue()
                && schedule.Definition.GetFieldOrder().Any(id => schedule.Definition.GetField(id).ParameterId == sharedId)
                && ((string[])Get(preview, "Notices")).Any(notice => notice.Contains(Area) && notice.Contains(schedule.Name))
                && floor.GetTypeId() != originalType;
        }
        finally { doc.Close(false); }
    }

    object Assign(Document doc, Floor floor, string slot)
    {
        var selection = Static("Management.SelectionService", "Read", doc, new[] { floor.Id.IntegerValue }, Stage, Kind);
        var snapshot = Get(selection, "Snapshot");
        var preview = Static("Management.SelectionService", "Classify", doc, snapshot, slot);
        var draft = New("Management.SelectionDraft", snapshot);
        Call(draft, "SetClassification", slot, Get(preview, "ProposedElements"));
        return Static("Management.SelectionService", "Write", doc, snapshot, Call(draft, "BuildRequests"));
    }

    void BindLegacy(Document doc, Guid guid, Category category)
    {
        var previous = doc.Application.SharedParametersFilename;
        var path = Path.Combine(run, "legacy-shared-parameters.txt");
        File.WriteAllText(path, "# Revit shared parameters\r\n*META\tVERSION\tMINVERSION\r\nMETA\t2\t1\r\n", System.Text.Encoding.Unicode);
        try
        {
            doc.Application.SharedParametersFilename = path;
            var group = doc.Application.OpenSharedParameterFile().Groups.Create("Legacy fixture");
            var definition = group.Definitions.Create(new ExternalDefinitionCreationOptions(Area, ParameterType.Text) { GUID = guid });
            var categories = doc.Application.Create.NewCategorySet();
            categories.Insert(category);
            if (!doc.ParameterBindings.Insert(definition, doc.Application.Create.NewInstanceBinding(categories), BuiltInParameterGroup.PG_DATA))
                throw new InvalidOperationException("Could not bind legacy fixture parameter.");
        }
        finally { doc.Application.SharedParametersFilename = previous; }
    }

    static Floor CreateFloor(Document doc, FloorType type, Level level, double x)
    {
        var polygon = new[] { new XYZ(x, 0, level.Elevation), new XYZ(x + 10, 0, level.Elevation),
            new XYZ(x + 10, 10, level.Elevation), new XYZ(x, 10, level.Elevation) };
        var profile = new CurveArray();
        for (var i = 0; i < polygon.Length; i++) profile.Append(Line.CreateBound(polygon[i], polygon[(i + 1) % polygon.Length]));
        return doc.Create.NewFloor(profile, type, level, false);
    }

    static void InTransaction(Document doc, Action action)
    {
        using (var tx = new Transaction(doc, "Stilt assignment test fixture"))
        {
            tx.Start();
            action();
            if (tx.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Fixture transaction failed.");
        }
    }

    Type PluginType(string name) => plugin.GetType("Hifc.Revit." + name, true);
    object New(string type, params object[] args) => Activator.CreateInstance(PluginType(type), Flags, null, args, null);
    object Static(string type, string method, params object[] args) => Invoke(PluginType(type), null, method, args);
    static object Call(object target, string method, params object[] args) => Invoke(target.GetType(), target, method, args);
    static object Get(object value, string name) => value.GetType().GetProperty(name, Flags).GetValue(value);
    static object Invoke(Type type, object target, string name, object[] args) => type.GetMethods(Flags).Single(method =>
        method.Name == name && method.GetParameters().Length == args.Length && method.GetParameters().Select((p, i) =>
            args[i] == null ? !p.ParameterType.IsValueType : p.ParameterType.IsInstanceOfType(args[i])).All(value => value)).Invoke(target, args);
}
