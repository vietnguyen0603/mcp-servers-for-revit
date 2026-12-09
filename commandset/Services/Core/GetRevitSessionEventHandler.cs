using System.Diagnostics;
using System.IO;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Models.Common;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Services.Core
{
    /// <summary>
    ///     Read-only snapshot of the Revit session: machine/user identity, Revit
    ///     version and process, the active document, the active view and any
    ///     activated viewport or sheet. Opens no transaction and never claims to
    ///     detect a pending modal dialog.
    /// </summary>
    public class GetRevitSessionEventHandler : JsonParameterEventHandler
    {
        public override string GetName() => "Get Revit Session";

        protected override AIResult<object> Run(UIDocument uiDoc, JObject parameters)
        {
            return Build(uiDoc.Document.Application, uiDoc.Document, uiDoc, parameters);
        }

        protected override AIResult<object> RunWithApplication(UIApplication app, JObject parameters)
        {
            var uiDoc = app.ActiveUIDocument;
            return Build(app.Application, uiDoc?.Document, uiDoc, parameters);
        }

        private static AIResult<object> Build(Application application, Document document, UIDocument uiDoc,
            JObject parameters)
        {
            if (application == null)
                return Fail("No active Revit document.");

            var session = new JObject
            {
                ["machineName"] = Environment.MachineName,
                ["windowsUser"] = Environment.UserName,
                ["revitUserName"] = application.Username,
                ["processId"] = Process.GetCurrentProcess().Id,
                ["revitVersionName"] = application.VersionName,
                ["revitVersionNumber"] = application.VersionNumber
            };
            if (document != null)
                session["activeDocument"] = DocumentInfo(document);

            var activeView = uiDoc?.ActiveView;
            var ui = new JObject
            {
                ["activeViewName"] = activeView?.Name,
                ["activeViewId"] = activeView?.Id.GetValue(),
                ["documentIsModifiable"] = document != null && document.IsModifiable
            };
            var activatedId = ActivatedViewportOrSheetId(document, uiDoc, activeView);
            if (activatedId.HasValue)
                ui["activatedViewportOrSheetId"] = activatedId.Value;

            var response = new JObject
            {
                ["success"] = true,
                ["session"] = session,
                ["ui"] = ui
            };
            if (parameters.Value<bool?>("includeOpenDocuments") ?? true)
                response["openDocuments"] = new JArray(application.Documents.Cast<Document>()
                    .OrderBy(open => open.Title, StringComparer.Ordinal)
                    .Select(OpenDocumentInfo));

            return Ok($"Connected to Revit {application.VersionName}.", response);
        }

        private static JObject DocumentInfo(Document document)
        {
            var result = new JObject
            {
                ["title"] = document.Title,
                ["path"] = string.IsNullOrEmpty(document.PathName) ? null : document.PathName,
                ["isFamilyDocument"] = document.IsFamilyDocument,
                ["isModel"] = !document.IsFamilyDocument,
                ["isRevitLink"] = document.IsLinked,
                ["isWorkshared"] = document.IsWorkshared,
                ["isModified"] = document.IsModified
            };
            var centralTitle = CentralTitle(document);
            if (centralTitle != null)
                result["centralTitle"] = centralTitle;
            return result;
        }

        private static JObject OpenDocumentInfo(Document document)
        {
            return new JObject
            {
                ["title"] = document.Title,
                ["path"] = string.IsNullOrEmpty(document.PathName) ? null : document.PathName,
                ["isFamilyDocument"] = document.IsFamilyDocument,
                ["isModel"] = !document.IsFamilyDocument,
                ["isModified"] = document.IsModified
            };
        }

        private static string CentralTitle(Document document)
        {
            if (!document.IsWorkshared)
                return null;
            try
            {
                var central = document.GetWorksharingCentralModelPath();
                var path = central == null ? null : ModelPathUtils.ConvertModelPathToUserVisiblePath(central);
                return string.IsNullOrEmpty(path) ? null : Path.GetFileName(path);
            }
            catch (Exception)
            {
                // Cloud or detached models may not expose a central path.
                return null;
            }
        }

        /// <summary>
        ///     Id of the activated viewport, or of the active sheet when no
        ///     viewport is activated. An activated viewport owns its own UIView
        ///     whose id is the viewport element id, so the open UI views are the
        ///     only reliable source; the viewport lookup covers the case where
        ///     Revit reports the inner view as the active view.
        /// </summary>
        private static long? ActivatedViewportOrSheetId(Document document, UIDocument uiDoc, View activeView)
        {
            if (document == null || uiDoc == null)
                return null;

            try
            {
                foreach (var uiView in uiDoc.GetOpenUIViews())
                {
                    if (document.GetElement(uiView.ViewId) is Viewport viewport)
                        return viewport.Id.GetValue();
                }
            }
            catch (Exception)
            {
                // UI state is a best-effort proxy; never fail the whole report.
            }

            if (activeView is ViewSheet activeSheet)
                return activeSheet.Id.GetValue();

            if (activeView != null)
            {
                var candidates = new FilteredElementCollector(document).OfClass(typeof(Viewport)).Cast<Viewport>()
                    .Where(candidate => candidate.ViewId == activeView.Id)
                    .OrderBy(candidate => candidate.Id.GetValue()).ToList();
                if (candidates.Count == 0)
                    return null;
                if (candidates.Count == 1)
                    return candidates[0].Id.GetValue();

                var openSheets = OpenSheetIds(document, uiDoc);
                var onOpenSheet = candidates.FirstOrDefault(candidate => openSheets.Contains(candidate.SheetId.GetValue()));
                return (onOpenSheet ?? candidates[0]).Id.GetValue();
            }

            return null;
        }

        private static HashSet<long> OpenSheetIds(Document document, UIDocument uiDoc)
        {
            var ids = new HashSet<long>();
            try
            {
                foreach (var uiView in uiDoc.GetOpenUIViews())
                {
                    if (document.GetElement(uiView.ViewId) is ViewSheet sheet)
                        ids.Add(sheet.Id.GetValue());
                }
            }
            catch (Exception)
            {
                // Best effort only.
            }
            return ids;
        }
    }
}
