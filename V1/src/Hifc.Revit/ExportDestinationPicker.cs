using System;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Hifc.Reference;
using Hifc.Revit.Management;

namespace Hifc.Revit
{
    internal static class ExportDestinationPicker
    {
        internal static ModelDetection Detect(Document doc)
            =>CaseWorkflow.Detect(new FilteredElementCollector(doc).WhereElementIsNotElementType()
                .Where(CaseScanJob.IsModelRecord).Select(e=>CaseModelReader.InventoryForDetection(doc,e)).ToArray());
        internal static string DefaultPath(Document doc,string kind,DateTime date)
        {
            var directory=ExportFileNaming.InitialDirectory(doc.PathName,Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
            var names=ExportFileNaming.SuggestNames(doc.PathName,doc.Title,kind);
            return ExportFileNaming.NextPathForNames(directory,names.ProjectName,names.BuildingName,PlatformContext.Stage(doc),kind,date);
        }
        internal static string Pick(UIApplication ui)
        {
            var doc=ui.ActiveUIDocument.Document;
            ManagerController.EnsureExportReady(doc);
            var stage=PlatformContext.Stage(doc);
            if(stage!="报规"&&stage!="施工图")throw new InvalidOperationException("请先在模型属性管理中人工确认报规或施工图阶段，再导出 IFC。");
            var detection=Detect(doc);var kind=detection.Kind;
            var filenameKind=ExportFileNaming.FileKind(doc.PathName,doc.Title);
            if(kind!="总图"&&kind!="单体建筑"||filenameKind!=null&&filenameKind!=kind)
            {
                var question=new TaskDialog("H-IFC V1 · 确认导出模型类型") {
                    MainInstruction="模型内容与文件名尚不能一致确定类型，请确认本次导出类型。",
                    MainContent="模型识别："+kind+"\n文件名标识："+(filenameKind??"无明确标识")+"\n"+string.Join("\n",detection.Evidence),
                    CommonButtons=TaskDialogCommonButtons.Cancel,DefaultButton=TaskDialogResult.Cancel};
                question.AddCommandLink(TaskDialogCommandLinkId.CommandLink1,"按单体建筑导出");
                question.AddCommandLink(TaskDialogCommandLinkId.CommandLink2,"按总图导出");
                var answer=question.Show();
                if(answer==TaskDialogResult.CommandLink1)kind="单体建筑";
                else if(answer==TaskDialogResult.CommandLink2)kind="总图";
                else return null;
            }
            var directory=ExportFileNaming.InitialDirectory(doc.PathName,Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
            var preferences=new ExportDestinationStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "HIFC V1","ExportDestinations"),ModelReader.Key(doc),kind);
            var window=new ExportNamingWindow(doc.PathName,doc.Title,stage,kind,()=>DateTime.Now,directory,preferences);
            new System.Windows.Interop.WindowInteropHelper(window).Owner=ui.MainWindowHandle;
            window.BrowseDirectory=current=> {
                using(var dialog=new System.Windows.Forms.FolderBrowserDialog {Description="选择 IFC 保存文件夹",SelectedPath=current,ShowNewFolderButton=true})
                    return dialog.ShowDialog(new DialogOwner(new System.Windows.Interop.WindowInteropHelper(window).Handle))==System.Windows.Forms.DialogResult.OK?dialog.SelectedPath:null;
            };
            // Confirmation reads the current date and recomputes the version. The
            // existing export review still displays this path before writing.
            if(window.ShowDialog()!=true)return null;
            if(window.SaveWarning!=null)TaskDialog.Show("H-IFC V1 · 导出设置",window.SaveWarning);
            return window.ConfirmedPath;
        }
        sealed class DialogOwner:System.Windows.Forms.IWin32Window
        {public IntPtr Handle {get;}internal DialogOwner(IntPtr handle){Handle=handle;}}
    }
}
