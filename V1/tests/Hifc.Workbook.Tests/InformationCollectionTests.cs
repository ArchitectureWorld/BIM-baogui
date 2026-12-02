using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using Hifc.Reference;

internal static class InformationCollectionTests
{
    static readonly XNamespace Main="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    static string Write(string profile=PlatformRules.ProfileId)
    {
        var path=Path.Combine(Program.Output,"information-"+Guid.NewGuid().ToString("N")+".xlsx");
        var method=typeof(ReportingWorkbookTemplate).GetMethod("WriteForModelWithRules");
        Program.Assert(method!=null,"Model export does not receive the current rule profile");
        method.Invoke(null,new object[]{path,"单体建筑","综合楼",new[]{"1F","1F 容积率0","RF"},profile});
        return path;
    }
    static XDocument Part(ZipArchive zip,string path) { using(var stream=zip.GetEntry(path).Open())return XDocument.Load(stream); }
    static XElement Field(XDocument sheet,string name,string level="")=>sheet.Descendants(Main+"row").Single(r=>Cell(r,"B")==name&&Cell(r,"A")==level);
    static string Cell(XElement row,string column)=>row.Elements(Main+"c").FirstOrDefault(c=>(string)c.Attribute("r")==column+(string)row.Attribute("r"))?.Value??"";
    static XElement Validation(XDocument sheet,string field)
    {
        var address="C"+(string)Field(sheet,field).Attribute("r");
        return sheet.Descendants(Main+"dataValidation").Single(v=>((string)v.Attribute("sqref")).Split(' ').Contains(address));
    }
    static string[] Options(ZipArchive zip,XDocument sheet,string field)
    {
        var row=Field(sheet,field);var address="C"+(string)row.Attribute("r");
        var validation=sheet.Descendants(Main+"dataValidation").Single(v=>((string)v.Attribute("sqref")).Split(' ').Contains(address));
        Program.Assert((string)validation.Attribute("type")=="list"&&(string)validation.Attribute("errorStyle")=="stop"&&(string)validation.Attribute("showErrorMessage")=="1","Invalid text is not rejected by list validation");
        Program.Assert((string)validation.Attribute("allowBlank")=="1"&&(string)validation.Attribute("showDropDown")!="1","Blank template or dropdown arrow disabled");
        var formula=validation.Element(Main+"formula1").Value.TrimStart('=');
        var book=Part(zip,"xl/workbook.xml");var range=book.Descendants(Main+"definedName").Single(n=>(string)n.Attribute("name")==formula).Value;
        var split=range.LastIndexOf('!');var title=range.Substring(0,split).Trim('\'').Replace("''","'");
        var info=book.Descendants(Main+"sheet").Single(s=>(string)s.Attribute("name")==title);
        Program.Assert((string)info.Attribute("state")=="hidden"||(string)info.Attribute("state")=="veryHidden","Option dictionary is visible as a business table");
        XNamespace rel="http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        var id=(string)info.Attribute(rel+"id");var target=(string)Part(zip,"xl/_rels/workbook.xml.rels").Root.Elements().Single(r=>(string)r.Attribute("Id")==id).Attribute("Target");
        var addresses=range.Substring(split+1).Replace("$","").Split(':');
        var column=new string(addresses[0].TakeWhile(char.IsLetter).ToArray());
        var first=int.Parse(addresses[0].Substring(column.Length));var last=int.Parse(addresses[1].Substring(column.Length));
        var data=Part(zip,"xl/"+target);
        return data.Descendants(Main+"row").Where(r=>int.Parse((string)r.Attribute("r"))>=first&&int.Parse((string)r.Attribute("r"))<=last).Select(r=>Cell(r,column)).ToArray();
    }
    internal static void Run()
    {
        Program.Check("information_collection_footprint_dropdown_is_next_to_each_floor_area",()=>{
            var path=Write();
            using(var zip=ZipFile.OpenRead(path))
            {
                var sheet=Part(zip,"xl/worksheets/sheet1.xml");
                Program.Assert(Cell(sheet.Descendants(Main+"row").Single(r=>(int)r.Attribute("r")==4),"E")=="建筑基底","Missing footprint column");
                Program.Assert(!sheet.Descendants(Main+"t").Any(t=>t.Value=="备注"),"Notes column still exists");
                foreach(var name in new[]{"1F","1F 容积率0","RF"})
                {
                    var row=Field(sheet,"楼层面积",name);
                    var address="E"+(string)row.Attribute("r");
                    Program.Assert(Cell(row,"E")==""&&sheet.Descendants(Main+"dataValidation").Any(v=>(string)v.Attribute("sqref")==address&&(string)v.Attribute("type")=="list"),"Missing blank footprint dropdown for "+name);
                }
            }
            var table=ReportingWorkbookReader.Read(path).Tables.Single();
            Program.Assert(table.Items.Count(i=>i.Field=="建筑基底")==3,"Footprint source cells did not survive import");
        });
        Program.Check("information_collection_footprint_requires_one_confirmed_existing_floor",()=>{
            var table=ReportingWorkbookReader.Read(Write()).Tables.Single();
            table.Items.Single(i=>i.Field=="计容面积").Value="50.5";
            table.Items.Single(i=>i.Field=="不计容面积").Value="0";
            var switches=table.Items.Where(i=>i.Field=="建筑基底").ToArray();
            switches[0].Value="否";
            switches[1].Value="是";
            var model=PlannerTests.Model().Take(1).Concat(switches.Select((item,i)=>{
                var id="base-"+i;
                var field=PlannerTests.Field("建筑基底",i==0?"1":"0","Boolean",FloorAreaPolicy.FloorSet);
                field.OwnerUniqueId=id;
                return new ModelElementCheck{Id=i+10,UniqueId=id,Name=item.LevelName,Entity="IfcBuildingStorey",
                    Building="综合楼",Fields=new[]{field}};
            })).ToArray();
            var plan=ReportingWorkbookPlanner.Build(table,model,"单体建筑");
            var newBase=plan.Changes.Single(c=>c.ElementUniqueId=="base-1");
            var original=plan.Changes.Single(c=>c.ElementUniqueId=="base-0");
            Program.Assert(newBase.Value=="1"&&original.Value=="0"&&original.IsConflict&&newBase.IsConflict,
                "Workbook did not resolve the yes/no values to their exact existing floors");
            newBase.Selected=true;
            bool rejected=false;
            try {ReportingWorkbookPlanner.Decide(plan);}
            catch(InvalidOperationException e){rejected=e.Message.Contains("其他基底标高");}
            Program.Assert(rejected,"An existing base was silently left selected");
            original.Selected=true;
            Program.Assert(ReportingWorkbookPlanner.Decide(plan).BaseLevelUniqueId=="base-1","Chosen base did not reach the decision");
            switches[2].Value="是";
            Program.Assert(ReportingWorkbookPlanner.Build(table,model,"单体建筑").Issues.Any(i=>i.Contains("选择一层")),
                "Multiple affirmative floor selections were accepted");
        });
        Program.Check("information_collection_area_review_fields_and_numeric_validation",()=>{
            using(var zip=ZipFile.OpenRead(Write()))
            {
                var sheet=Part(zip,"xl/worksheets/sheet1.xml");
                foreach(var property in new[]{"计容面积","不计容面积"})
                {
                    var row=Field(sheet,property);
                    Program.Assert(Cell(row,"F")=="必填"&&Cell(row,"D")=="m²"&&Cell(row,"C")=="","Missing blank required area review field "+property);
                }
                foreach(var property in new[]{"计容面积","不计容面积","建筑面积","地坪标高","户数","地上建筑层数","地下建筑层数"})
                {
                    var rule=Validation(sheet,property);
                    var whole=property.Contains("层数")||property=="户数";
                    Program.Assert((string)rule.Attribute("type")== (whole?"whole":"decimal"),"Wrong numeric input type for "+property);
                    Program.Assert((string)rule.Attribute("errorStyle")=="stop"&&(string)rule.Attribute("showErrorMessage")=="1","Missing Excel input enforcement");
                    if(property!="地坪标高")Program.Assert(rule.Element(Main+"formula1").Value=="0","Zero unavailable or negative values allowed for "+property);
                }
            }
        });
        Program.Check("information_collection_requires_area_review_and_rejects_pasted_bad_types",()=>{
            var table=ReportingWorkbookReader.Read(Write()).Tables.Single();
            var model=PlannerTests.Model();
            model[0].Fields=model[0].Fields.Concat(new[]{PlannerTests.Field("户数","","Integer")}).ToArray();
            var fields=table.Items.Where(i=>i.Field=="计容面积"||i.Field=="不计容面积").ToArray();
            Program.Assert(fields.Length==2,"Missing review fields");
            bool rejected=false;
            try {ReportingWorkbookPlanner.Decide(ReportingWorkbookPlanner.Build(table,model,"单体建筑"));}
            catch(InvalidOperationException ex){rejected=ex.Message.Contains("计容面积")&&ex.Message.Contains("必填");}
            Program.Assert(rejected,"Blank required values could be staged");
            fields.Single(i=>i.Field=="计容面积").Value="82.75";
            fields.Single(i=>i.Field=="不计容面积").Value="0";
            table.Items.Single(i=>i.Field=="户数").Value="1.5";
            table.Items.Single(i=>i.Field=="建筑面积").Value="-1";
            table.Items.Single(i=>i.Field=="民用建筑").Value="可能";
            var plan=ReportingWorkbookPlanner.Build(table,model,"单体建筑");
            Program.Assert(plan.Changes.Where(c=>new[]{"户数","建筑面积","民用建筑"}.Contains(c.Property)).Count(c=>!c.CanSelect)==3,
                "Pasted invalid values became selectable");
            var saved=ReportingWorkbookPlanner.Decide(plan,false);
            Program.Assert(saved.TargetBuildingUniqueId=="building-1"&&saved.Changes.Length==0&&saved.References.Length==2
                &&saved.References.Any(r=>r.Field=="计容面积"&&r.Value=="82.75")&&saved.References.Any(r=>r.Field=="不计容面积"&&r.Value=="0"),
                "Review values were lost or became model write requests");
        });
        Program.Check("information_collection_has_clean_title_blank_inputs_and_actual_levels",()=>{
            var path=Write();using(var zip=ZipFile.OpenRead(path)) {
                var sheet=Part(zip,"xl/worksheets/sheet1.xml");
                Program.Assert(sheet.Descendants(Main+"t").Any(t=>t.Value=="信息收集表"),"User-facing title not updated");
                var text=string.Join("\n",sheet.Descendants(Main+"t").Select(t=>t.Value));
                Program.Assert(!text.Contains("HIFC 报规属性导入 v1")&&!text.Contains("一栋一张表")&&!text.Contains("空白保留模型现值")&&!text.Contains("已有值冲突"),"Internal import instructions remain visible");
            }
            var table=ReportingWorkbookReader.Read(path).Tables.Single();
            Program.Assert(table.Items.All(i=>i.Value==""),"A default option or model value was prefilled");
            Program.Assert(!table.Items.Any(i=>i.Field=="总用地面积"||i.Field=="建筑密度"),"Unmapped planning fields entered the building form");
            Program.Assert(table.Items.Where(i=>i.Field=="楼层面积").Select(i=>i.LevelName).SequenceEqual(new[]{"1F","1F 容积率0","RF"}),"Floor identities were changed");
        });
        Program.Check("information_collection_required_marks_match_plugin_rules",()=>{
            using(var zip=ZipFile.OpenRead(Write())) {
                var sheet=Part(zip,"xl/worksheets/sheet1.xml");
                var properties=CaseWorkflow.ForModel("报规","单体建筑",PlatformRules.ProfileId).SelectMany(r=>r.Properties)
                    .Where(p=>!p.NativeGroup&&p.Binding=="实例"&&new[]{"Pset_建筑技术信息属性集","Pset_申报信息属性集"}.Contains(p.PropertySet)).GroupBy(p=>p.Property).Select(g=>g.First());
                foreach(var p in properties) {
                    var required=new FieldCheck{Property=p.Property,PropertySet=p.PropertySet,RuleProfileId=PlatformRules.ProfileId}.RequiredForSubmission;
                    Program.Assert((Cell(Field(sheet,p.Property),"F")=="必填")==required,"Required marker differs for "+p.Property);
                }
                var row=Field(sheet,"建筑用途名称");Program.Assert(Cell(row,"F")=="必填","Building use is not marked required");
                var cell=row.Elements(Main+"c").Single(c=>(string)c.Attribute("r")=="F"+(string)row.Attribute("r"));
                var styles=Part(zip,"xl/styles.xml");var style=styles.Root.Element(Main+"cellXfs").Elements().ElementAt((int)cell.Attribute("s"));
                var font=styles.Root.Element(Main+"fonts").Elements().ElementAt((int)style.Attribute("fontId"));
                Program.Assert(font.Element(Main+"color")!=null,"Required text lacks visual emphasis");
            }
        });
        Program.Check("information_collection_dropdowns_match_plugin_building_classification",()=>{
            using(var zip=ZipFile.OpenRead(Write())) {
                var sheet=Part(zip,"xl/worksheets/sheet1.xml");
                foreach(var name in new[]{"建筑类型名称","建筑类别","建筑用途名称"})
                    Program.Assert(Options(zip,sheet,name).SequenceEqual(ClassificationInputs.Choices("Pset_建筑技术信息属性集",name)),"Dropdown differs from plugin for "+name);
                Program.Assert(Options(zip,sheet,"建筑用途名称").SequenceEqual(new[]{"裙房","塔楼"}),"Building-use options changed");
                Program.Assert(Options(zip,sheet,"民用建筑").SequenceEqual(new[]{"是","否"}),"Boolean editor differs from plugin");
                Program.Assert(Options(zip,sheet,"结构类型").Contains("框架,剪力墙"),"Comma-containing option was split");
            }
        });
        Program.Check("information_collection_legacy_rule_options_remain_aligned",()=>{
            using(var zip=ZipFile.OpenRead(Write(""))) {
                var options=Options(zip,Part(zip,"xl/worksheets/sheet1.xml"),"建筑类型名称");
                Program.Assert(options.Contains("厂房")&&options.Contains("办公"),"Existing old-case editor choices lost");
            }
        });
        Program.Check("information_collection_selected_values_round_trip_and_invalid_choices_are_rejected",()=>{
            var path=Write();
            using(var zip=ZipFile.Open(path,ZipArchiveMode.Update)) {
                var sheet=Part(zip,"xl/worksheets/sheet1.xml");
                foreach(var pair in new[]{new[]{"建筑类型名称","公建"},new[]{"建筑用途名称","塔楼"},new[]{"民用建筑","否"},new[]{"计容面积","70"},new[]{"不计容面积","0"}}) {
                    var row=Field(sheet,pair[0]);row.Elements(Main+"c").Single(c=>(string)c.Attribute("r")=="C"+(string)row.Attribute("r")).Descendants(Main+"t").Single().Value=pair[1];
                }
                zip.GetEntry("xl/worksheets/sheet1.xml").Delete();using(var stream=zip.CreateEntry("xl/worksheets/sheet1.xml").Open())sheet.Save(stream);
            }
            var model=PlannerTests.Model();
            model[0].Fields=model[0].Fields.Concat(new[]{PlannerTests.Field("建筑类型名称"),PlannerTests.Field("建筑用途名称")}).ToArray();
            foreach(var field in model[0].Fields)field.RuleProfileId=PlatformRules.ProfileId;
            var table=ReportingWorkbookReader.Read(path).Tables.Single();
            var plan=ReportingWorkbookPlanner.Build(table,model,"单体建筑");
            var decision=ReportingWorkbookPlanner.Decide(plan);
            Program.Assert(decision.Changes.Any(c=>c.Property=="建筑用途名称"&&c.Value=="塔楼")&&decision.Changes.Any(c=>c.Property=="民用建筑"&&c.Value=="0"),"Selected values lost field identity or false value");
            table.Items.Single(i=>i.Field=="建筑用途名称").Value="办公用房";
            bool rejected=false;
            try {ReportingWorkbookPlanner.Decide(ReportingWorkbookPlanner.Build(table,model,"单体建筑"));}catch(InvalidOperationException){rejected=true;}
            Program.Assert(rejected,"An invalid pasted classification bypassed plugin import validation");
        });
    }
}
