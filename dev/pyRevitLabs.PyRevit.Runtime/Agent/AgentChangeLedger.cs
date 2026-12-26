using System;
using System.Collections.Generic;
using System.Linq;

namespace PyRevitLabs.PyRevit.Runtime.Agent {
    /// <summary>Who changed an element; an element both touched carries both.</summary>
    [Flags]
    internal enum AgentChangeSource { None = 0, Agent = 1, User = 2 }

    internal enum AgentChangeStatus { Added, Modified, Deleted }

    internal enum AgentElementKind { View, Sheet, Schedule, FamilyOrType, Element }

    /// <summary>What reset a document's change list last.</summary>
    internal enum AgentBaselineCause { Joined, Saved, Synchronized }

    /// <summary>
    /// What the panel shows about an element, read while the element existed, because Revit
    /// reports only the id of a deleted one.
    /// </summary>
    internal sealed class AgentElementInfo {
        public AgentElementInfo(
            AgentElementKind kind, string category, string name, string typeName = null, string levelName = null,
            bool isRegenerated = false) {
            Kind = kind;
            Category = category;
            Name = name;
            TypeName = typeName;
            LevelName = levelName;
            IsRegenerated = isRegenerated;
        }

        public AgentElementKind Kind { get; }
        public string Category { get; }
        public string Name { get; }
        public string TypeName { get; }
        public string LevelName { get; }

        /// <summary>
        /// A kind of element Revit rewrites on its own when others change, such as a room, a tag,
        /// a dimension or a schedule.
        /// </summary>
        public bool IsRegenerated { get; }
    }

    /// <summary>An element's net change since the document's baseline.</summary>
    internal sealed class AgentChangedElement {
        public AgentChangedElement(
            long id, AgentChangeStatus status, AgentChangeSource sources, bool isSideEffect, AgentElementInfo info) {
            Id = id;
            Status = status;
            Sources = sources;
            IsSideEffect = isSideEffect;
            Info = info;
        }

        public long Id { get; }
        public AgentChangeStatus Status { get; }

        /// <summary>
        /// Who changed it on purpose; for a side effect, whose changes made Revit touch it.
        /// </summary>
        public AgentChangeSource Sources { get; }

        /// <summary>
        /// Never changed on purpose as far as the ledger can tell: Revit modified it while
        /// elements were added or deleted, or it is of a kind Revit rewrites on its own.
        /// </summary>
        public bool IsSideEffect { get; }

        /// <summary>Null when the element was deleted before it was ever read.</summary>
        public AgentElementInfo Info { get; }
    }

    /// <summary>The element ids one committed transaction or rolled-back group reported.</summary>
    internal sealed class AgentChangePart {
        public AgentChangePart(
            IEnumerable<long> addedIds, IEnumerable<long> modifiedIds, IEnumerable<long> deletedIds,
            IEnumerable<string> names = null, bool isRollback = false) {
            Added = addedIds.ToArray();
            Modified = modifiedIds.ToArray();
            Deleted = deletedIds.ToArray();
            Names = names?.ToArray() ?? new string[0];
            IsRollback = isRollback;
        }

        public IReadOnlyList<long> Added { get; }
        public IReadOnlyList<long> Modified { get; }
        public IReadOnlyList<long> Deleted { get; }

        /// <summary>The transaction names Revit reported.</summary>
        public IReadOnlyList<string> Names { get; }

        /// <summary>A transaction group rolled back the transactions <see cref="Names"/> lists.</summary>
        public bool IsRollback { get; }

        /// <summary>
        /// The parts that stayed in the model: a rollback takes out the latest earlier part of each
        /// name it lists, and is kept itself only when it matches none.
        /// </summary>
        public static IReadOnlyList<AgentChangePart> WithoutRolledBack(IEnumerable<AgentChangePart> parts) {
            var kept = new List<AgentChangePart>();
            foreach (var part in parts) {
                var matched = false;
                if (part.IsRollback)
                    foreach (var name in part.Names.Reverse()) {
                        var index = kept.FindLastIndex(earlier => earlier.Names.Contains(name));
                        if (index < 0)
                            continue;
                        kept.RemoveAt(index);
                        matched = true;
                    }
                if (!matched)
                    kept.Add(part);
            }
            return kept;
        }
    }

    /// <summary>One document's net changes, as the panel lists them.</summary>
    internal sealed class AgentDocumentChanges {
        public AgentDocumentChanges(
            string key, string title, AgentBaselineCause cause, DateTime baselineUtc,
            IReadOnlyList<AgentChangedElement> elements) {
            Key = key;
            Title = title;
            Cause = cause;
            BaselineUtc = baselineUtc;
            Elements = elements;
        }

        public string Key { get; }
        public string Title { get; }
        public AgentBaselineCause Cause { get; }
        public DateTime BaselineUtc { get; }

        /// <summary>In the order the elements were first changed.</summary>
        public IReadOnlyList<AgentChangedElement> Elements { get; }
    }

    /// <summary>
    /// What changed in each tracked document since it joined an agent session or was last saved
    /// or synchronized, folded to one net state per element. Pure logic with no Revit dependency;
    /// <see cref="AgentChangeWatch"/> feeds it.
    /// </summary>
    /// <remarks>
    /// Changes are kept as the undo steps Revit holds, so undoing one takes exactly its elements
    /// back out and redoing puts them back. An undo that reaches past the baseline is a change of
    /// its own against the saved model, and redoing it cancels it.
    /// Revit names an undone transaction group after the group, not after the transactions
    /// recorded here, so the steps of one batch (see <see cref="CloseBatch"/>) are taken back
    /// until the undone ids are accounted for.
    /// The list is memory only and is lost when Revit closes. Every member is safe to call from
    /// any thread; <see cref="Changed"/> is raised on the thread that made the change, after the
    /// lock is released.
    /// </remarks>
    internal sealed class AgentChangeLedger {
        private readonly object sync = new object();
        private readonly List<Book> books = new List<Book>();
        private long version;
        private long batch;

        public event Action Changed;

        /// <summary>
        /// Marks that Revit went idle, so no transaction group spans the steps recorded before and
        /// after this call.
        /// </summary>
        public void CloseBatch() {
            lock (sync)
                batch++;
        }

        /// <summary>Rises whenever <see cref="Snapshot"/> may have changed.</summary>
        public long Version {
            get {
                lock (sync)
                    return version;
            }
        }

        public bool IsTracked(string key) {
            lock (sync)
                return Find(key) != null;
        }

        /// <summary>Starts an empty list for a document; a tracked document keeps its list.</summary>
        /// <param name="highestId">
        /// The highest element id in the document now. A deletion above it, of an element never
        /// listed as added, was created since the baseline and is left out: Revit doesn't list
        /// every element a family load creates.
        /// </param>
        public void Track(string key, string title, DateTime nowUtc, long highestId) {
            lock (sync) {
                if (Find(key) != null)
                    return;
                books.Add(new Book(key, title, nowUtc, highestId));
                version++;
            }
            OnChanged();
        }

        public void Forget(string key) {
            Edit(key, book => books.Remove(book));
        }

        /// <summary>Empties a document's list, as after it was saved or synchronized.</summary>
        public void Reset(string key, string title, AgentBaselineCause cause, DateTime nowUtc, long highestId) {
            Edit(key, book => book.Reset(title, cause, nowUtc, highestId));
        }

        /// <summary>Remembers what an element is, for the list and for after it is deleted.</summary>
        public void Describe(string key, long id, AgentElementInfo info) {
            lock (sync) {
                var book = Find(key);
                if (book == null || !book.Describe(id, info))
                    return;
                version++;
            }
        }

        public bool IsDescribed(string key, long id) {
            lock (sync)
                return Find(key)?.IsDescribed(id) == true;
        }

        /// <summary>Publishes descriptions added since the last change.</summary>
        public void NotifyDescribed() {
            OnChanged();
        }

        /// <summary>Adds one undo step: a committed transaction, or a kept agent run.</summary>
        /// <param name="name">The name Revit gives the step in its undo history.</param>
        /// <param name="parts">
        /// The step's transactions and group rollbacks, oldest first; what was rolled back is left out.
        /// </param>
        public void Record(string key, AgentChangeSource source, string name, params AgentChangePart[] parts) {
            Edit(key, book => book.Record(new Step(source, name, batch, AgentChangePart.WithoutRolledBack(parts))));
        }

        /// <param name="names">The transaction names Revit reports as undone.</param>
        /// <param name="undo">The ids Revit reports for the undo itself.</param>
        public void Undo(string key, IEnumerable<string> names, AgentChangePart undo) {
            Edit(key, book => book.Undo(names.ToList(), undo, batch));
        }

        /// <param name="names">The transaction names Revit reports as redone.</param>
        /// <param name="redo">The ids Revit reports for the redo itself.</param>
        public void Redo(string key, IEnumerable<string> names, AgentChangePart redo) {
            Edit(key, book => book.Redo(names.ToList(), redo, batch));
        }

        /// <summary>Takes out the latest steps a rolled-back transaction group names.</summary>
        public void RollBack(string key, IEnumerable<string> names) {
            Edit(key, book => book.RollBack(names.ToList()));
        }

        /// <summary>Every tracked document's net changes, in the order they were tracked.</summary>
        public IList<AgentDocumentChanges> Snapshot() {
            lock (sync)
                return books.Select(book => book.Snapshot()).ToList();
        }

        private void Edit(string key, Action<Book> edit) {
            lock (sync) {
                var book = Find(key);
                if (book == null)
                    return;
                edit(book);
                version++;
            }
            OnChanged();
        }

        private Book Find(string key) {
            return books.FirstOrDefault(book => book.Key == key);
        }

        private void OnChanged() {
            Changed?.Invoke();
        }

        private sealed class Step {
            public Step(
                AgentChangeSource source, string name, long batch, IReadOnlyList<AgentChangePart> parts,
                bool revertsSaved = false) {
                Source = source;
                Name = name ?? string.Empty;
                Batch = batch;
                Parts = parts;
                RevertsSaved = revertsSaved;
            }

            public AgentChangeSource Source { get; }
            public string Name { get; }
            public long Batch { get; }
            public IReadOnlyList<AgentChangePart> Parts { get; }

            /// <summary>An undo of something older than the baseline.</summary>
            public bool RevertsSaved { get; }

            public IEnumerable<long> Added => Parts.SelectMany(part => part.Added);
            public IEnumerable<long> Deleted => Parts.SelectMany(part => part.Deleted);
            public IEnumerable<long> Ids => Parts.SelectMany(part => part.Added.Concat(part.Modified).Concat(part.Deleted));
        }

        private sealed class Net {
            public AgentChangeStatus Status;
            public AgentChangeSource OnPurpose;
            public AgentChangeSource AsSideEffect;
        }

        private sealed class Book {
            private readonly List<Step> done = new List<Step>();
            private readonly List<(IList<string> Names, List<Step> Steps)> undone = new List<(IList<string>, List<Step>)>();
            private readonly Dictionary<long, AgentElementInfo> known = new Dictionary<long, AgentElementInfo>();
            private readonly Dictionary<string, string> strings = new Dictionary<string, string>();
            private string title;
            private AgentBaselineCause cause = AgentBaselineCause.Joined;
            private DateTime baselineUtc;
            private long highestId;
            private AgentDocumentChanges snapshot;
            private HashSet<long> listed;

            public Book(string key, string title, DateTime nowUtc, long highestId) {
                Key = key;
                this.title = title;
                baselineUtc = nowUtc;
                this.highestId = highestId;
            }

            public string Key { get; }

            public void Reset(string newTitle, AgentBaselineCause newCause, DateTime nowUtc, long newHighestId) {
                title = newTitle;
                cause = newCause;
                baselineUtc = nowUtc;
                highestId = newHighestId;
                done.Clear();
                undone.Clear();
                Invalidate();
            }

            /// <returns>Whether the element is in the list, so the list shows something new.</returns>
            public bool Describe(long id, AgentElementInfo info) {
                known[id] = new AgentElementInfo(
                    info.Kind, Shared(info.Category), info.Name, Shared(info.TypeName), Shared(info.LevelName), info.IsRegenerated);
                if (listed == null)
                    listed = new HashSet<long>(done.SelectMany(step => step.Ids));
                if (!listed.Contains(id))
                    return false;
                snapshot = null;
                return true;
            }

            public bool IsDescribed(long id) {
                return known.ContainsKey(id);
            }

            public void Record(Step step) {
                done.Add(step);
                undone.Clear();
                Invalidate();
            }

            public void Undo(IList<string> names, AgentChangePart undo, long batch) {
                var covered = new HashSet<long>(undo.Added.Concat(undo.Modified).Concat(undo.Deleted));
                var taken = new List<Step>();
                var remaining = names.ToList();
                while (done.Count > 0 && !done[done.Count - 1].RevertsSaved && remaining.Remove(done[done.Count - 1].Name))
                    Take(taken);
                if (remaining.Count > 0)
                    TakeGroup(taken, covered);
                if (taken.Count == 0) {
                    var revert = new Step(
                        AgentChangeSource.User, names.FirstOrDefault(), batch, new[] { undo }, revertsSaved: true);
                    done.Add(revert);
                    taken.Add(revert);
                }
                undone.Add((names, taken));
                Invalidate();
            }

            public void Redo(IList<string> names, AgentChangePart redo, long batch) {
                var last = undone.Count - 1;
                if (last >= 0 && undone[last].Names.Intersect(names).Any()) {
                    foreach (var step in undone[last].Steps)
                        if (step.RevertsSaved)
                            done.Remove(step);
                        else
                            done.Add(step);
                    undone.RemoveAt(last);
                }
                else
                    done.Add(new Step(AgentChangeSource.User, names.FirstOrDefault(), batch, new[] { redo }));
                Invalidate();
            }

            public void RollBack(IList<string> names) {
                foreach (var name in names.Reverse()) {
                    var index = done.FindLastIndex(step => step.Name == name);
                    if (index >= 0)
                        done.RemoveAt(index);
                }
                Invalidate();
            }

            private void Invalidate() {
                snapshot = null;
                listed = null;
            }

            public AgentDocumentChanges Snapshot() {
                return snapshot ?? (snapshot = new AgentDocumentChanges(Key, title, cause, baselineUtc, Fold()));
            }

            private void TakeGroup(List<Step> taken, HashSet<long> covered) {
                if (done.Count == 0 || (taken.Count == 0 && !done[done.Count - 1].Ids.Any(covered.Contains)))
                    return;
                var groupBatch = taken.Count > 0 ? taken[0].Batch : done[done.Count - 1].Batch;
                while (done.Count > 0 && done[done.Count - 1].Batch == groupBatch && !done[done.Count - 1].RevertsSaved) {
                    var explained = new HashSet<long>(taken.SelectMany(step => step.Ids));
                    var createdWhatWasTaken = done[done.Count - 1].Added.Intersect(taken.SelectMany(step => step.Deleted)).Any();
                    if (covered.IsSubsetOf(explained) && !createdWhatWasTaken)
                        return;
                    Take(taken);
                }
            }

            private void Take(List<Step> taken) {
                taken.Insert(0, done[done.Count - 1]);
                done.RemoveAt(done.Count - 1);
            }

            private List<AgentChangedElement> Fold() {
                var net = new Dictionary<long, Net>();
                var order = new List<long>();
                foreach (var step in done)
                    foreach (var part in step.Parts) {
                        var categorized = part.Added.Concat(part.Modified).Concat(part.Deleted).Any(id => !IsUncategorized(id));
                        var addsOrDeletes = part.Added.Concat(part.Deleted).Any(id => !IsUncategorized(id));
                        var modifiesOnPurpose = part.Modified.Any(id => !IsUncategorized(id) && !IsRegenerated(id));

                        void Touch(long id, AgentChangeStatus status) {
                            if (!net.TryGetValue(id, out var item)) {
                                item = new Net { Status = status };
                                net[id] = item;
                                order.Add(id);
                            }
                            else if (status != AgentChangeStatus.Modified)
                                item.Status = status == AgentChangeStatus.Added && item.Status == AgentChangeStatus.Deleted
                                    ? AgentChangeStatus.Modified
                                    : status;
                            var sideEffect = (categorized && IsUncategorized(id))
                                || (status == AgentChangeStatus.Modified
                                    && (addsOrDeletes || (modifiesOnPurpose && IsRegenerated(id))));
                            if (sideEffect)
                                item.AsSideEffect |= step.Source;
                            else
                                item.OnPurpose |= step.Source;
                        }

                        foreach (var id in part.Added)
                            Touch(id, AgentChangeStatus.Added);
                        foreach (var id in part.Deleted) {
                            if (net.TryGetValue(id, out var item) && item.Status == AgentChangeStatus.Added)
                                net.Remove(id);
                            else if (item != null || id <= highestId)
                                Touch(id, AgentChangeStatus.Deleted);
                        }
                        foreach (var id in part.Modified)
                            Touch(id, AgentChangeStatus.Modified);
                    }

                return order.Distinct()
                    .Where(net.ContainsKey)
                    .Select(id => {
                        var item = net[id];
                        var isSideEffect = item.OnPurpose == AgentChangeSource.None;
                        return new AgentChangedElement(
                            id, item.Status, isSideEffect ? item.AsSideEffect : item.OnPurpose, isSideEffect,
                            known.TryGetValue(id, out var info) ? info : null);
                    })
                    .ToList();
            }

            /// <summary>
            /// Also true for an element never described: Revit hides some of its own from
            /// collectors, such as the framing types it generates, and reports them deleted.
            /// </summary>
            private bool IsUncategorized(long id) {
                return !known.TryGetValue(id, out var info) || (info.Category == null && info.Kind == AgentElementKind.Element);
            }

            private bool IsRegenerated(long id) {
                return known.TryGetValue(id, out var info) && info.IsRegenerated;
            }

            private string Shared(string value) {
                if (value == null)
                    return null;
                if (strings.TryGetValue(value, out var shared))
                    return shared;
                strings[value] = value;
                return value;
            }
        }
    }
}
