using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.DB.ExtensibleStorage;
using pyRevitLabs.Json.Linq;

namespace Autodesk.Revit.DB {
    internal enum TransactionStatus { Uninitialized, Started, RolledBack, Committed, Pending }
    internal enum FailureSeverity { Warning, Error }
    internal enum FailureProcessingResult { Continue, ProceedWithRollBack }
    internal sealed class ElementId { public long Value { get; set; } = 1; }
    internal sealed class Category { public string Name { get; set; } }
    internal class Element {
        public ElementId Id { get; set; }
        public Category Category { get; set; }
        public string Name { get; set; }
    }
    internal sealed class Family : Element { }
    internal class ElementType : Element { }
    internal sealed class FamilySymbol : ElementType { }
    internal sealed class WallType : ElementType { }
    internal sealed class Document {
        public string Title { get; set; } = "Test document";
        public string PathName { get; set; } = "";
        public bool IsValidObject { get; set; } = true;
        public bool IsLinked { get; set; }
        public bool IsReadOnly { get; set; }
        public bool IsModifiable { get; set; }
        public bool IsModified { get; set; }
        public bool IsWorkshared { get; set; }
        public bool IsDetached { get; set; }
        public Stack<string> UndoStack { get; } = new Stack<string>();
        public Dictionary<string, ElementId> CreatedByUndoEntry { get; } = new Dictionary<string, ElementId>();
        public bool ThrowOnDataStorageCreate { get; set; }
        public int DataStorageCreated { get; set; }
        public Action<ElementId> OnDataStorageCreated { get; set; }
        public bool ThrowOnDelete { get; set; }
        public ICollection<ElementId> Delete(ElementId id) {
            if (ThrowOnDelete)
                throw new InvalidOperationException("Delete failed.");
            Deleted.Add(id);
            return new[] { id };
        }
        public Action<IList<string>> GroupRolledBack { get; set; }
        public bool HasView { get; set; }
        public bool CloseSucceeds { get; set; } = true;
        public bool ThrowOnRollback { get; set; }
        public bool ThrowOnDispose { get; set; }
        public bool ThrowOnAssimilate { get; set; }
        public int AssimilateCalls { get; set; }
        public TransactionStatus RollbackStatus { get; set; } = TransactionStatus.RolledBack;
        public TransactionStatus StartStatus { get; set; } = TransactionStatus.Started;
        public TransactionStatus AssimilateStatus { get; set; } = TransactionStatus.Committed;
        public TransactionStatus CommitStatus { get; set; } = TransactionStatus.Committed;
        public int RollbackCalls { get; set; }
        public TransactionStatus TransactionStartStatus { get; set; } = TransactionStatus.Started;
        public int TransactionStarts { get; set; }
        public int OpenTransactions { get; set; }
        public int TransactionsRolledBackOnDispose { get; set; }
        public bool Close(bool save) {
            if (save)
                throw new InvalidOperationException("Cleanup must never save.");
            if (CloseSucceeds)
                IsValidObject = false;
            return CloseSucceeds;
        }
        public long HighestElementValue { get; set; } = long.MaxValue;
        public HashSet<ElementId> Deleted { get; } = new HashSet<ElementId>();
        public Dictionary<ElementId, Element> Elements { get; } = new Dictionary<ElementId, Element>();
        public Element GetElement(ElementId id) {
            if (Deleted.Contains(id))
                return null;
            return Elements.TryGetValue(id, out var element) ? element : new Element();
        }
    }
    internal sealed class TransactionGroup : IDisposable {
        private readonly Document document;
        private TransactionStatus status;
        public TransactionGroup(Document document, string name) { this.document = document; }
        public TransactionStatus Start() => status = document.StartStatus;
        public bool HasStarted() => status != TransactionStatus.Uninitialized;
        public bool HasEnded() => status == TransactionStatus.RolledBack || status == TransactionStatus.Committed;
        public TransactionStatus RollBack() {
            document.RollbackCalls++;
            if (document.ThrowOnRollback)
                throw new InvalidOperationException("Rollback failed.");
            if (document.RollbackStatus == TransactionStatus.RolledBack && document.UndoStack.Count > 0) {
                foreach (var entry in document.UndoStack)
                    if (document.CreatedByUndoEntry.TryGetValue(entry, out var created))
                        document.Deleted.Add(created);
                document.GroupRolledBack?.Invoke(new List<string>(document.UndoStack));
                document.UndoStack.Clear();
            }
            return status = document.RollbackStatus;
        }
        public TransactionStatus Assimilate() {
            document.AssimilateCalls++;
            if (document.ThrowOnAssimilate)
                throw new InvalidOperationException("Assimilate failed.");
            return status = document.AssimilateStatus;
        }
        public void Dispose() {
            if (document.ThrowOnDispose)
                throw new InvalidOperationException("Dispose failed.");
        }
    }
    internal sealed class Transaction : IDisposable {
        private readonly Document document;
        public Transaction(Document document, string name) { this.document = document; }
        private bool open;
        public TransactionStatus Start() {
            document.TransactionStarts++;
            if (document.TransactionStartStatus != TransactionStatus.Started)
                return document.TransactionStartStatus;
            open = true;
            document.OpenTransactions++;
            return TransactionStatus.Started;
        }
        public TransactionStatus Commit() {
            Close();
            return document.CommitStatus;
        }
        public void Dispose() {
            if (!open)
                return;
            Close();
            document.TransactionsRolledBackOnDispose++;
        }
        private void Close() {
            if (!open)
                return;
            open = false;
            document.OpenTransactions--;
        }
    }
    internal sealed class FailureMessage {
        private readonly FailureSeverity severity;
        private readonly string description;

        public FailureMessage(FailureSeverity severity = FailureSeverity.Error, string description = "Failure") {
            this.severity = severity;
            this.description = description;
        }

        public FailureSeverity GetSeverity() => severity;
        public string GetDescriptionText() => description;
        public IEnumerable<ElementId> GetFailingElementIds() => new ElementId[0];
    }
    internal sealed class FailuresAccessor {
        private readonly Document document;
        private readonly List<FailureMessage> messages;

        public FailuresAccessor(Document document = null, params FailureMessage[] messages) {
            this.document = document;
            this.messages = new List<FailureMessage>(messages);
        }

        public List<FailureMessage> DeletedWarnings { get; } = new List<FailureMessage>();
        public Document GetDocument() => document;
        public IEnumerable<FailureMessage> GetFailureMessages() => messages;
        public string GetTransactionName() => "Test transaction";
        public void DeleteWarning(FailureMessage message) { DeletedWarnings.Add(message); }
    }
}
namespace Autodesk.Revit.DB.ExtensibleStorage {
    internal sealed class DataStorage : Element {
        public static DataStorage Create(Document document) {
            if (document.ThrowOnDataStorageCreate)
                throw new InvalidOperationException("DataStorage creation failed.");
            var element = new DataStorage { Id = new ElementId() };
            document.Elements[element.Id] = element;
            var undoEntry = "DataStorage " + document.Elements.Count;
            document.UndoStack.Push(undoEntry);
            document.CreatedByUndoEntry[undoEntry] = element.Id;
            document.DataStorageCreated++;
            document.OnDataStorageCreated?.Invoke(element.Id);
            return element;
        }
    }
}
namespace Autodesk.Revit.Exceptions {
    internal class ApplicationException : Exception {
        public ApplicationException(string message) : base(message) { }
    }
}
namespace Autodesk.Revit.DB.Events {
    internal enum UndoOperation {
        TransactionCommitted, TransactionRolledBack, TransactionGroupRolledBack, TransactionUndone, TransactionRedone
    }
    internal class RevitAPIPreEventArgs : EventArgs {
        public bool Cancellable { get; set; } = true;
        public bool Cancelled { get; private set; }
        public void Cancel() { Cancelled = true; }
    }
    internal class DocumentEventArgs : RevitAPIPreEventArgs { public Document Document { get; set; } }
    internal sealed class DocumentSavingEventArgs : DocumentEventArgs { }
    internal sealed class DocumentSavingAsEventArgs : DocumentEventArgs { }
    internal sealed class DocumentClosingEventArgs : DocumentEventArgs { }
    internal sealed class DocumentSynchronizingWithCentralEventArgs : DocumentEventArgs { }
    internal sealed class DocumentCreatedEventArgs : DocumentEventArgs { }
    internal sealed class DocumentOpenedEventArgs : DocumentEventArgs { }
    internal sealed class DocumentPrintingEventArgs : DocumentEventArgs { }
    internal sealed class FileExportingEventArgs : RevitAPIPreEventArgs {
        public string Path { get; set; }
        public bool BackgroundOperation { get; set; }
    }
    internal sealed class ViewExportingEventArgs : RevitAPIPreEventArgs { }
    internal sealed class DocumentChangedEventArgs : EventArgs {
        public Document Document { get; set; }
        public IEnumerable<ElementId> Added { get; set; } = new[] { new ElementId() };
        public IEnumerable<ElementId> Deleted { get; set; } = new ElementId[0];
        public IEnumerable<ElementId> Modified { get; set; } = new ElementId[0];
        public UndoOperation Operation { get; set; } = UndoOperation.TransactionCommitted;
        public IEnumerable<string> Names { get; set; } = new[] { "Test transaction" };
        public Document GetDocument() => Document;
        public IEnumerable<ElementId> GetAddedElementIds() => Added;
        public IEnumerable<ElementId> GetDeletedElementIds() => Deleted;
        public IEnumerable<ElementId> GetModifiedElementIds() => Modified;
        public IEnumerable<string> GetTransactionNames() => Names;
    }
    internal sealed class FailuresProcessingEventArgs : EventArgs {
        private readonly FailuresAccessor accessor;

        public FailuresProcessingEventArgs(FailuresAccessor accessor = null) {
            this.accessor = accessor ?? new FailuresAccessor();
        }

        public FailureProcessingResult? Result { get; private set; }
        public FailuresAccessor GetFailuresAccessor() => accessor;
        public void SetProcessingResult(FailureProcessingResult result) { Result = result; }
    }
}
namespace Autodesk.Revit.ApplicationServices {
    internal sealed class Application {
        public List<Document> Documents { get; } = new List<Document>();
        public event EventHandler<DocumentChangedEventArgs> DocumentChanged;
        public event EventHandler<FailuresProcessingEventArgs> FailuresProcessing;
        public event EventHandler<DocumentSavingEventArgs> DocumentSaving;
        public event EventHandler<DocumentSavingAsEventArgs> DocumentSavingAs;
        public event EventHandler<FileExportingEventArgs> FileExporting;
        public event EventHandler<ViewExportingEventArgs> ViewExporting;
        public event EventHandler<DocumentPrintingEventArgs> DocumentPrinting;
        public event EventHandler<DocumentCreatedEventArgs> DocumentCreated;
        public event EventHandler<DocumentOpenedEventArgs> DocumentOpened;
        public event EventHandler<DocumentClosingEventArgs> DocumentClosing;
        public event EventHandler<DocumentSynchronizingWithCentralEventArgs> DocumentSynchronizingWithCentral;
        public void Open(Document document) {
            Documents.Add(document);
            DocumentOpened?.Invoke(this, new DocumentOpenedEventArgs { Document = document });
        }
        public void Create(Document document) {
            Documents.Add(document);
            DocumentCreated?.Invoke(this, new DocumentCreatedEventArgs { Document = document });
        }
        public void Change(
            Document document,
            IEnumerable<ElementId> added = null,
            IEnumerable<ElementId> deleted = null,
            IEnumerable<ElementId> modified = null,
            string transaction = "Test transaction") {
            document.UndoStack.Push(transaction);
            document.GroupRolledBack = names => RaiseGroupRolledBack(document, names);
            DocumentChanged?.Invoke(this, new DocumentChangedEventArgs {
                Document = document,
                Added = added ?? new[] { new ElementId() },
                Deleted = deleted ?? new ElementId[0],
                Modified = modified ?? new ElementId[0],
                Names = new[] { transaction },
            });
        }
        public void ClearUndoHistory(Document document) => document.UndoStack.Clear();
        public void RollBackGroup(Document document, int transactions, params string[] listedAs) {
            for (var index = 0; index < transactions; index++)
                document.UndoStack.Pop();
            RaiseGroupRolledBack(document, listedAs);
        }
        private void RaiseGroupRolledBack(Document document, IList<string> names) {
            DocumentChanged?.Invoke(this, new DocumentChangedEventArgs {
                Document = document,
                Added = new ElementId[0],
                Operation = UndoOperation.TransactionGroupRolledBack,
                Names = names,
            });
        }
        public FailureProcessingResult? ProcessFailures(FailuresAccessor accessor) {
            var args = new FailuresProcessingEventArgs(accessor);
            FailuresProcessing?.Invoke(this, args);
            return args.Result;
        }
        public bool Save(Document document, bool cancellable = true) {
            var args = new DocumentSavingEventArgs { Document = document, Cancellable = cancellable };
            DocumentSaving?.Invoke(this, args);
            return !args.Cancelled;
        }
        public bool CloseDocument(Document document) {
            var args = new DocumentClosingEventArgs { Document = document };
            DocumentClosing?.Invoke(this, args);
            return !args.Cancelled;
        }
        public bool SaveAs(Document document) {
            var args = new DocumentSavingAsEventArgs { Document = document };
            DocumentSavingAs?.Invoke(this, args);
            return !args.Cancelled;
        }
        public bool ExportFile(string path = null, bool background = false) {
            var args = new FileExportingEventArgs { Path = path, BackgroundOperation = background };
            FileExporting?.Invoke(this, args);
            return !args.Cancelled;
        }
        public bool ExportView() {
            var args = new ViewExportingEventArgs();
            ViewExporting?.Invoke(this, args);
            return !args.Cancelled;
        }
        public bool Print(Document document) {
            var args = new DocumentPrintingEventArgs { Document = document };
            DocumentPrinting?.Invoke(this, args);
            return !args.Cancelled;
        }
        public bool Synchronize(Document document) {
            var args = new DocumentSynchronizingWithCentralEventArgs { Document = document };
            DocumentSynchronizingWithCentral?.Invoke(this, args);
            return !args.Cancelled;
        }
    }
}
namespace Autodesk.Revit.UI {
    internal sealed class UIApplication {
        public Autodesk.Revit.ApplicationServices.Application Application { get; } = new Autodesk.Revit.ApplicationServices.Application();
        public UIDocument ActiveUIDocument { get; set; }
    }
    internal sealed class UIDocument {
        public UIDocument(Document document) { Document = document; }
        public Document Document { get; }
        public List<int> GetOpenUIViews() => Document.HasView ? new List<int> { 1 } : new List<int>();
    }
    internal enum ExternalEventRequest { Accepted, Pending, Denied, TimedOut }
    internal interface IExternalEventHandler {
        void Execute(UIApplication app);
        string GetName();
    }
    internal sealed class ExternalEvent {
        public Func<ExternalEventRequest> OnRaise { get; set; }
        public ExternalEventRequest Raise() => OnRaise();
    }
}
namespace PyRevitLabs.PyRevit.Runtime.Agent {
    internal sealed class AgentDialogCapture {
        public AgentDialogCapture(Autodesk.Revit.UI.UIApplication app) { }
        public JArray Dialogs { get; } = new JArray();
        public void Disarm() { }
    }
    internal static class AgentIds {
        public static long ToValue(ElementId id) => id.Value;
        public static long HighestValue(Document doc) => doc.HighestElementValue;
    }
}
namespace pyRevitLabs.PyRevit {
    internal static class PyRevitConfigs {
        public static string GetAgentEngine() => "ironpython";
        public static bool IsAgentKeyManaged(string key) => false;
    }
    internal static class PyRevitConsts {
        public const string ConfigsAgentEngineKey = "engine";
    }
}
namespace pyRevitLabs.NLog {
    internal sealed class Logger {
        public void Error(string message, params object[] args) { }
        public void Warn(string message, params object[] args) { }
        public void Warn(System.Exception exception, string message, params object[] args) { }
        public void Debug(string message, params object[] args) { }
    }
    internal static class LogManager {
        public static Logger GetCurrentClassLogger() => new Logger();
    }
}
