using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Hifc.Reference
{
    public static class ReportingWorkbookTemplate
    {
        static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        static readonly XNamespace Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        static readonly XNamespace PackageRel = "http://schemas.openxmlformats.org/package/2006/relationships";
        sealed class Field
        {
            internal string Level="",Name,Unit="";
            internal string Type;
            internal bool Required, HasFootprintSelection;
            internal string[] Choices=new string[0];
        }
        sealed class OptionLists
        {
            internal string SheetName;
            internal readonly List<string[]> Values=new List<string[]>();
            internal readonly List<XElement> Names=new List<XElement>();
            internal string Add(string[] values)
            {
                var index=Values.FindIndex(v=>v.SequenceEqual(values));
                if(index<0)
                {
                    index=Values.Count;Values.Add(values);
                    var column=Column(index);var name="_HIFC_Options_"+(index+1);
                    Names.Add(new XElement(Main+"definedName",new XAttribute("name",name),"'"+SheetName.Replace("'","''")+"'!$"+column+"$1:$"+column+"$"+values.Length));
                }
                return "_HIFC_Options_"+(index+1);
            }
            internal XDocument Sheet()
            {
                var rows=Enumerable.Range(0,Values.Max(v=>v.Length)).Select(r=>new XElement(Main+"row",new XAttribute("r",r+1),
                    Values.Select((values,c)=>r<values.Length?TextCell(Column(c)+(r+1),values[r],0):null)));
                return new XDocument(new XElement(Main+"worksheet",new XElement(Main+"sheetData",rows)));
            }
        }
        public static void Write(string path, IEnumerable<string> buildingNames, bool includeSite = true)
            => WriteWithRules(path,buildingNames,includeSite,null);
        public static void WriteWithRules(string path,IEnumerable<string> buildingNames,bool includeSite,string ruleProfileId)
        {
            ValidatePath(path);
            var names = (buildingNames ?? new string[0]).Select(n => (n ?? "").Trim()).Distinct(StringComparer.Ordinal).ToArray();
            if (names.Length == 0) names = new[] { "" };
            if (names.Length > 100) throw new InvalidOperationException("模板楼栋超过 100 栋，请分批导出。");
            var sheets = new List<Tuple<string, XDocument>>(); var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if(includeSite)used.Add("总图");
            var titles=names.Select(name=>SheetName(name,used)).ToArray();
            var options=new OptionLists {SheetName=SheetName("_选项",used)};
            if (includeSite) { used.Add("总图"); sheets.Add(Tuple.Create("总图", SiteSheet(ruleProfileId,options))); }
            for(var i=0;i<names.Length;i++)sheets.Add(Tuple.Create(titles[i],BuildingSheet(names[i],null,ruleProfileId,options)));
            WriteTemplate(path,sheets,options);
        }
        public static void WriteForModel(string path, string kind, string buildingName, IEnumerable<string> levelNames)
            => WriteForModelWithRules(path,kind,buildingName,levelNames,null);
        public static void WriteForModelWithRules(string path,string kind,string buildingName,IEnumerable<string> levelNames,string ruleProfileId)
        {
            ValidatePath(path);
            if (kind != "总图" && kind != "单体建筑")
                throw new InvalidOperationException("请确认当前模型属于总图或单体建筑后导出报规表。");
            var sheets = new List<Tuple<string, XDocument>>();
            var used=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var title=SheetName(kind=="总图"?"总图":buildingName,used);
            var options=new OptionLists {SheetName=SheetName("_选项",used)};
            if (kind == "总图") sheets.Add(Tuple.Create(title, SiteSheet(ruleProfileId,options)));
            else
            {
                var name = (buildingName ?? "").Trim();
                var levels = (levelNames ?? new string[0]).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.Ordinal).ToArray();
                sheets.Add(Tuple.Create(title, BuildingSheet(name,levels,ruleProfileId,options)));
            }
            WriteTemplate(path,sheets,options);
        }
        static void WriteTemplate(string path,List<Tuple<string,XDocument>> sheets,OptionLists options)
        {
            if(options.Values.Count>0)sheets.Add(Tuple.Create(options.SheetName,options.Sheet()));
            WriteSheets(path,sheets,Styles(),options.Names,options.SheetName);
        }
        public static string[] ActualLevelNames(ModelElementCheck[] elements, PlanningSettings settings)
        {
            var rows = elements ?? new ModelElementCheck[0];
            var selected = new HashSet<string>(settings?.LevelsConfirmed == true
                ? settings.BuildingLevelUniqueIds ?? new string[0] : new string[0], StringComparer.Ordinal);
            var measurementSlots = BuildingAreaStatistics.Slots.Concat(new[] { "室内停车场" }).ToArray();
            foreach (var row in rows.Where(r => r.Classified && measurementSlots.Contains(r.Slot) &&
                string.IsNullOrEmpty(r.Issue) && string.IsNullOrEmpty(r.CoverageNote) && !string.IsNullOrEmpty(r.LevelUniqueId)))
                selected.Add(row.LevelUniqueId);
            return rows.Where(r => r.Entity == "IfcBuildingStorey" && selected.Contains(r.UniqueId) && !string.IsNullOrWhiteSpace(r.Name))
                .OrderBy(r => r.LevelElevationM ?? double.MaxValue).ThenBy(r => r.Id)
                .Select(r => r.Name).Distinct(StringComparer.Ordinal).ToArray();
        }
        static void ValidatePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !string.Equals(Path.GetExtension(path), ".xlsx", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("模板文件应使用 .xlsx 扩展名。");
        }
        internal static void WriteSheets(string path, IList<Tuple<string, XDocument>> sheets, XDocument styles,IEnumerable<XElement> definedNames=null,string hiddenSheetName=null)
        {
            // CreateNew also protects an original source file if a caller bypasses the save dialog.
            using (var file = new FileStream(Path.GetFullPath(path), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
            {
                var types = XNamespace.Get("http://schemas.openxmlformats.org/package/2006/content-types");
                WritePart(zip, "[Content_Types].xml", new XDocument(new XElement(types + "Types",
                    new XElement(types + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                    new XElement(types + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
                    ContentType(types, "/xl/workbook.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"),
                    ContentType(types, "/xl/styles.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"),
                    sheets.Select((s, i) => ContentType(types, "/xl/worksheets/sheet" + (i + 1) + ".xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml")))));
                WritePart(zip, "_rels/.rels", new XDocument(new XElement(PackageRel + "Relationships", Relationship("rId1", "officeDocument", "xl/workbook.xml"))));
                WritePart(zip, "xl/workbook.xml", new XDocument(new XElement(Main + "workbook", new XAttribute(XNamespace.Xmlns + "r", Rel),
                    new XElement(Main + "sheets", sheets.Select((s, i) => new XElement(Main + "sheet", new XAttribute("name", s.Item1), new XAttribute("sheetId", i + 1), new XAttribute(Rel + "id", "rId" + (i + 1)),s.Item1==hiddenSheetName?new XAttribute("state","veryHidden"):null))),
                    definedNames!=null&&definedNames.Any()?new XElement(Main+"definedNames",definedNames):null)));
                WritePart(zip, "xl/_rels/workbook.xml.rels", new XDocument(new XElement(PackageRel + "Relationships",
                    sheets.Select((s, i) => Relationship("rId" + (i + 1), "worksheet", "worksheets/sheet" + (i + 1) + ".xml")), Relationship("styles", "styles", "styles.xml"))));
                WritePart(zip, "xl/styles.xml", styles);
                for (int i = 0; i < sheets.Count; i++) WritePart(zip, "xl/worksheets/sheet" + (i + 1) + ".xml", sheets[i].Item2);
            }
        }
        static XElement ContentType(XNamespace ns, string name, string type) => new XElement(ns + "Override", new XAttribute("PartName", name), new XAttribute("ContentType", type));
        static XElement Relationship(string id, string type, string target) => new XElement(PackageRel + "Relationship", new XAttribute("Id", id), new XAttribute("Type", Rel.NamespaceName + "/" + type), new XAttribute("Target", target));
        static void WritePart(ZipArchive zip, string name, XDocument xml)
        {
            using (var stream = zip.CreateEntry(name).Open()) using (var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true })) xml.Save(writer);
        }
        static string SheetName(string name, HashSet<string> used)
        {
            var text = new string((string.IsNullOrWhiteSpace(name) ? "单体建筑" : name).Where(c => !":\\/?*[]".Contains(c) && !char.IsControl(c)).ToArray()).Trim('\'');
            if (text.Length == 0) text = "单体建筑";
            if (text.Length > 31) text = text.Substring(0, 31);
            var candidate = text; int suffix = 1;
            while (!used.Add(candidate)) { var tail = "_" + (++suffix); candidate = text.Substring(0, Math.Min(text.Length, 31 - tail.Length)) + tail; }
            return candidate;
        }
        static XDocument BuildingSheet(string building,string[] levelNames,string profile,OptionLists options)
        {
            var fields = CaseWorkflow.ForModel("报规","单体建筑",profile).SelectMany(r=>r.Properties)
                .Where(p => !p.NativeGroup && p.Binding == "实例" && new[]{"Pset_建筑技术信息属性集","Pset_申报信息属性集"}.Contains(p.PropertySet))
                .GroupBy(p => p.Property).Select(g => g.First()).ToArray();
            var rows = fields.Select(p => Describe(p,profile)).ToList();
            rows.InsertRange(rows.FindIndex(r=>r.Name=="建筑面积")+1,ReportingWorkbookInputRules.BuildingReviewAreas.Select(name=>
                new Field {Name=name,Type="Real",Unit="m²",Required=true}));
            var areaProperty=CaseExportPolicy.PropertiesForSlot("建筑楼层",profile).First(p=>p.Property=="楼层面积");
            foreach (var level in levelNames ?? new[] { "（填写实际楼层名称）" })
            {
                var row=Describe(areaProperty,profile);row.Level=level;row.HasFootprintSelection=true;rows.Add(row);
            }
            return Sheet("单体建筑",building,rows,options);
        }
        static Field Describe(ReferenceProperty property,string profile)
            => new Field {Name=property.Property,Type=property.ExportType,Unit=PropertyUnits.Canonical(property.Property,property.ExportType)??"",
                Required=new FieldCheck {PropertySet=property.PropertySet,Property=property.Property,RuleProfileId=profile}.RequiredForSubmission,
                Choices=property.ExportType=="Boolean"?new[]{"是","否"}:FieldInputOptions.Choices(profile,property.PropertySet,property.Property).Where(v=>!string.IsNullOrWhiteSpace(v)).Distinct(StringComparer.Ordinal).ToArray()};
        static XDocument SiteSheet(string profile,OptionLists options)
        {
            var fields = new[] { "总建筑面积", "建筑密度", "容积率", "绿地总面积", "绿地率", "规划净用地面积", "规划总用地面积", "地上计容面积", "地上不计容面积", "地下计容面积", "地下不计容面积", "建筑物占地面积", "机动车位数", "非机动车位数", "建筑限高", "海拔限高" };
            var rows=fields.Select(p=>new Field {Name=p,Type=p.EndsWith("车位数",StringComparison.Ordinal)?"Integer":"Real",
                Unit=p=="建筑密度"||p=="绿地率"?"%":p.EndsWith("面积",StringComparison.Ordinal)?"m²":""}).ToList();
            var net=CaseExportPolicy.PropertiesForSlot("规划净用地",profile).First(p=>p.Property=="投影面积");
            rows.Single(r=>r.Name=="规划净用地面积").Required=Describe(net,profile).Required;
            return Sheet("总图","",rows,options);
        }
        static XDocument Sheet(string kind,string building,IList<Field> fields,OptionLists options)
        {
            bool buildingSheet=kind=="单体建筑";
            var columns=buildingSheet?new[]{"楼层","属性名称","值","单位","建筑基底","必填项"}:new[]{"楼层","属性名称","值","单位","必填项"};
            var widths=buildingSheet?new[]{20,27,27,10,14,11}:new[]{20,27,27,10,11};
            var lastColumn=Column(columns.Length-1);
            var footprint=new Field{Name="建筑基底",Choices=new[]{"是","否"}};
            var rows=new List<XElement>{Row(1,new[]{"信息收集表"},4,32),Row(2,new[]{"模型类型",kind}),
                Row(3,new[]{"建筑名称",building}),Row(4,columns,1)};
            var validations=new List<XElement>();
            for(var i=0;i<fields.Count;i++)
            {
                var field=fields[i];var number=i+5;
                var values=new List<string>{field.Level,field.Name,"",field.Unit};
                if(buildingSheet)values.Add("");
                values.Add(field.Required?"必填":"");
                var row=Row(number,values.ToArray());
                row.Elements(Main+"c").Single(c=>(string)c.Attribute("r")=="C"+number).SetAttributeValue("s",2);
                if(field.Required)foreach(var cell in row.Elements(Main+"c").Where(c=>(string)c.Attribute("r")=="B"+number||(string)c.Attribute("r")==lastColumn+number))cell.SetAttributeValue("s",3);
                rows.Add(row);
                var validation=InputValidation(field,"C"+number,options);
                if(validation!=null)validations.Add(validation);
                if(field.HasFootprintSelection)
                {
                    row.Elements(Main+"c").Single(c=>(string)c.Attribute("r")=="E"+number).SetAttributeValue("s",2);
                    validations.Add(InputValidation(footprint,"E"+number,options));
                }
            }
            return new XDocument(new XElement(Main + "worksheet",
                new XElement(Main + "sheetViews", new XElement(Main + "sheetView", new XAttribute("workbookViewId", 0),
                    new XElement(Main + "pane", new XAttribute("ySplit", 4), new XAttribute("topLeftCell", "A5"), new XAttribute("activePane", "bottomLeft"), new XAttribute("state", "frozen")))),
                new XElement(Main + "cols", widths.Select((width, i) => new XElement(Main + "col", new XAttribute("min", i + 1), new XAttribute("max", i + 1), new XAttribute("width", width), new XAttribute("customWidth", 1)))),
                new XElement(Main + "sheetData", rows),new XElement(Main+"autoFilter",new XAttribute("ref","A4:"+lastColumn+(fields.Count+4))),
                new XElement(Main+"mergeCells",new XAttribute("count",1),new XElement(Main+"mergeCell",new XAttribute("ref","A1:"+lastColumn+"1"))),
                validations.Count>0?new XElement(Main+"dataValidations",new XAttribute("count",validations.Count),validations):null));
        }
        static XElement InputValidation(Field field,string address,OptionLists options)
        {
            bool list=field.Choices.Length>0,whole=field.Type=="Integer";
            if(!list&&!ReportingWorkbookInputRules.IsNumeric(field.Type))return null;
            bool nonNegative=!list&&ReportingWorkbookInputRules.IsNonNegative(field.Name,field.Type);
            var type=list?"list":whole?"whole":"decimal";
            var numberKind=whole?"整数":"数值，可含小数";
            var message=list?"请从下拉列表选择。":"请填写"+(nonNegative?"非负":"")+numberKind+"。";
            var minimum=nonNegative?"0":whole?int.MinValue.ToString(CultureInfo.InvariantCulture):decimal.MinValue.ToString(CultureInfo.InvariantCulture);
            var maximum=whole?int.MaxValue.ToString(CultureInfo.InvariantCulture):decimal.MaxValue.ToString(CultureInfo.InvariantCulture);
            return new XElement(Main+"dataValidation",new XAttribute("type",type),
                list?new XAttribute("showDropDown",0):new XAttribute("operator","between"),new XAttribute("allowBlank",1),
                new XAttribute("showInputMessage",1),new XAttribute("showErrorMessage",1),new XAttribute("errorStyle","stop"),
                new XAttribute("errorTitle","填写内容不符合要求"),new XAttribute("error",message),
                new XAttribute("promptTitle",field.Name),new XAttribute("prompt",message),new XAttribute("sqref",address),
                new XElement(Main+"formula1",list?options.Add(field.Choices):minimum),
                list?null:new XElement(Main+"formula2",maximum));
        }
        static XElement Row(int number,string[] values,int style=0,int height=24)
            => new XElement(Main+"row",new XAttribute("r",number),new XAttribute("ht",height),new XAttribute("customHeight",1),
                values.Select((value,i)=>TextCell(Column(i)+number,value,style)));
        static XElement TextCell(string address,string value,int style)
            => new XElement(Main+"c",new XAttribute("r",address),new XAttribute("t","inlineStr"),new XAttribute("s",style),
                new XElement(Main+"is",new XElement(Main+"t",new XAttribute(XNamespace.Xml+"space","preserve"),value??"")));
        static string Column(int index)
        {
            var result="";
            do {result=(char)('A'+index%26)+result;index=index/26-1;}while(index>=0);
            return result;
        }
        static XDocument Styles()=>XDocument.Parse("<styleSheet xmlns='"+Main.NamespaceName+"'>"+
            "<fonts count='5'><font><sz val='11'/><name val='Microsoft YaHei'/></font><font><b/><color rgb='FFFFFFFF'/><sz val='11'/><name val='Microsoft YaHei'/></font><font><b/><color rgb='FFC62828'/><sz val='11'/><name val='Microsoft YaHei'/></font><font><b/><color rgb='FF245A70'/><sz val='18'/><name val='Microsoft YaHei'/></font><font><color rgb='FF174A8B'/><sz val='11'/><name val='Microsoft YaHei'/></font></fonts>"+
            "<fills count='4'><fill><patternFill patternType='none'/></fill><fill><patternFill patternType='gray125'/></fill><fill><patternFill patternType='solid'><fgColor rgb='FF245A70'/></patternFill></fill><fill><patternFill patternType='solid'><fgColor rgb='FFEDF5FF'/></patternFill></fill></fills>"+
            "<borders count='2'><border/><border><bottom style='hair'><color rgb='FFD6DEE5'/></bottom></border></borders>"+
            "<cellStyleXfs count='1'><xf numFmtId='0' fontId='0' fillId='0' borderId='0'/></cellStyleXfs>"+
            "<cellXfs count='5'>"+Style(0,0,1)+Style(1,2,1)+Style(4,3,1)+Style(2,0,1)+Style(3,0,0)+
            "</cellXfs><cellStyles count='1'><cellStyle name='Normal' xfId='0' builtinId='0'/></cellStyles></styleSheet>");
        static string Style(int font,int fill,int border)
            =>"<xf numFmtId='0' fontId='"+font+"' fillId='"+fill+"' borderId='"+border+"' xfId='0' applyFill='1' applyFont='1' applyBorder='1'><alignment vertical='center' wrapText='1'/></xf>";
    }
}
