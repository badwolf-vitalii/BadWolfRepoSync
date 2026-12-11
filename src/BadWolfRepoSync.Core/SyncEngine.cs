using System.IO;

namespace BadWolfRepoSync.Core;

public sealed class SyncEngine
{
    private readonly LocalStore store;
    private readonly RepositoryScanner scanner = new();
    public SyncEngine(LocalStore store) => this.store = store;

    private async Task<PairState> ReadPair(ProjectProfile profile)
    {
        var pair = await scanner.ReadPairAsync(profile.GitHubPath, profile.AzurePath, profile.IgnoreRules);
        string local = SafeFiles.Normalize(store.Root);
        if (new[] { pair.GitHub.Root, pair.Azure.Root }.Any(root =>
            SafeFiles.Same(root, local) || SafeFiles.Inside(root, local) || SafeFiles.Inside(local, root)))
            throw new InvalidOperationException("The application storage and repository roots must not overlap.");
        return pair;
    }

    public async Task<ScanPlan> ScanAsync(ProjectProfile profile, SyncDirection direction)
    {
        var pair = await ReadPair(profile);
        return await Task.Run(() =>
        {
            var baseline = store.LoadBaseline(pair.Key);
            int equal = 0;
            foreach (var file in pair.GitHub.Files.Values)
            {
                if (pair.Azure.Files.TryGetValue(file.RelativePath, out var other) &&
                    file.RelativePath == other.RelativePath && file.Hash == other.Hash)
                {
                    equal++;
                    StoreObject(SafeFiles.Resolve(pair.GitHub.Src, file.RelativePath), file.Hash);
                    baseline[file.RelativePath] = file.Hash;
                }
            }
            foreach (string key in baseline.Keys.ToArray())
                if (!pair.GitHub.Files.ContainsKey(key) && !pair.Azure.Files.ContainsKey(key))
                    baseline.Remove(key);
            store.SaveBaseline(pair.Key, baseline);
            return new ScanPlan(pair, direction, profile.IgnoreRules, BuildRows(pair, direction, baseline), equal);
        });
    }

    private void StoreObject(string path, string hash)
    {
        string target = store.BasePath(hash);
        if (!File.Exists(target)) SafeFiles.CopyVerified(path, target, hash, false);
    }

    private static List<ChangeRow> BuildRows(PairState pair, SyncDirection direction, Dictionary<string, string> baseline)
    {
        bool mirror = direction == SyncDirection.AzureToGitHub;
        var source = mirror ? pair.Azure : pair.GitHub;
        var dest = mirror ? pair.GitHub : pair.Azure;
        var paths = source.Files.Keys.Union(dest.Files.Keys, StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase);
        var rows = new List<ChangeRow>();
        foreach (string path in paths)
        {
            source.Files.TryGetValue(path, out var left);
            dest.Files.TryGetValue(path, out var right);
            string? sh = left?.Hash, dh = right?.Hash;
            baseline.TryGetValue(path, out var bh);
            void Add(ChangeKind kind, string reason, bool allowed, bool recommended = false)
            {
                var row = new ChangeRow { RelativePath = path, Kind = kind, Reason = reason,
                    SourceHash = sh, DestinationHash = dh, BaseHash = bh, CanApply = allowed, Recommended = recommended };
                row.IsSelected = recommended;
                rows.Add(row);
            }
            if (left != null && right != null && left.RelativePath != right.RelativePath)
            {
                Add(ChangeKind.Blocked, "Case-only path difference; rename manually.", false);
                continue;
            }
            if (sh == dh) continue;
            try
            {
                // A missing Git-visible path is not necessarily absent on disk.
                // Never overwrite or delete an ignored file or a directory occupying that path.
                if (SafeFiles.HashIfFile(SafeFiles.Resolve(source.Src, path)) != sh ||
                    SafeFiles.HashIfFile(SafeFiles.Resolve(dest.Src, path)) != dh)
                {
                    Add(ChangeKind.Blocked, "An ignored or non-enumerated file occupies this path.", false);
                    continue;
                }
            }
            catch (IOException e)
            {
                Add(ChangeKind.Blocked, e.Message, false);
                continue;
            }
            if (mirror)
            {
                Add(sh == null ? ChangeKind.Deleted : dh == null ? ChangeKind.Added : ChangeKind.Modified,
                    "Azure is authoritative for this refresh.", true, true);
            }
            else if (bh == null)
            {
                if (sh == null) Add(ChangeKind.Preserved, "Azure-only file; no common baseline.", false);
                else if (dh == null) Add(ChangeKind.Added, "GitHub-only file; confirm addition.", true);
                else Add(ChangeKind.Review, "Different files without a known common base; review first.", true);
            }
            else if (sh == bh)
            {
                // The source still matches the common baseline. Do not select
                // destination-only changes automatically, but allow an explicit
                // restore, replacement or merge through the ordinary selection.
                Add(ChangeKind.Preserved, dh == null
                    ? "Deleted only in Azure; select to restore from GitHub."
                    : "Modified only in Azure; review before replacing or merging.", true);
            }
            else if (dh == bh)
            {
                if (sh == null) Add(ChangeKind.Deleted, "Deleted in GitHub since the common baseline; confirm deletion.", true);
                else Add(ChangeKind.Modified, "Only GitHub changed since the common baseline.", true, true);
            }
            else
            {
                Add(ChangeKind.Conflict, "Both sides changed since the common baseline; review or merge.", true);
            }
        }
        return rows;
    }

    private static bool SameRow(ChangeRow a, ChangeRow b) => a.RelativePath == b.RelativePath &&
        a.SourceHash == b.SourceHash && a.DestinationHash == b.DestinationHash &&
        a.BaseHash == b.BaseHash && a.Kind == b.Kind && b.CanApply;

    public async Task<SyncTransaction> ApplyAsync(ProjectProfile profile, ScanPlan plan, IReadOnlyList<ChangeRow> selection)
    {
        if (selection.Count == 0) throw new InvalidOperationException("Select at least one change.");
        if (profile.IgnoreRules != plan.IgnoreRules || selection.Any(r => !r.CanApply || !plan.Rows.Contains(r)) ||
            selection.Select(r => r.RelativePath).Distinct(StringComparer.OrdinalIgnoreCase).Count() != selection.Count)
            throw new InvalidOperationException("Invalid or outdated selection; scan again.");
        if (plan.Direction == SyncDirection.AzureToGitHub &&
            (selection.Count != plan.Rows.Count || plan.Rows.Any(r => !r.CanApply || r.MergedFile != null)))
            throw new InvalidOperationException("Full refresh requires all differences to be applicable and included, with no merge results.");
        var pair = await ReadPair(profile);
        if (pair.Key != plan.Pair.Key) throw new InvalidOperationException("Repository roots or branches changed; scan again.");
        return await Task.Run(() =>
        {
            if (store.History().Any(t => SameRoots(t, pair) && t.Status is "Prepared" or "NeedsRecovery" or "Undoing"))
                throw new InvalidOperationException("An incomplete transaction exists for these repositories. Recover it before applying changes.");
            var baseline = store.LoadBaseline(pair.Key);
            var fresh = BuildRows(pair, plan.Direction, baseline).ToDictionary(r => r.RelativePath, StringComparer.OrdinalIgnoreCase);
            foreach (var row in selection)
                if (!fresh.TryGetValue(row.RelativePath, out var current) || !SameRow(row, current))
                    throw new InvalidOperationException("Preview is stale: " + row.RelativePath + ". Scan again.");
            bool mirror = plan.Direction == SyncDirection.AzureToGitHub;
            var source = mirror ? pair.Azure : pair.GitHub;
            var dest = mirror ? pair.GitHub : pair.Azure;
            if (mirror && source.Files.Count == 0 && dest.Files.Count != 0)
                throw new InvalidOperationException("Refusing to refresh from an empty Azure src inventory.");
            if (mirror && (fresh.Count != plan.Rows.Count || plan.Rows.Any(r =>
                !fresh.TryGetValue(r.RelativePath, out var f) || f.SourceHash != r.SourceHash ||
                f.DestinationHash != r.DestinationHash || f.Kind != r.Kind)))
                throw new InvalidOperationException("The mirror inventory changed; scan again.");
            var transaction = new SyncTransaction
            {
                PairKey = pair.Key, GitHubRoot = pair.GitHub.Root, AzureRoot = pair.Azure.Root,
                DestinationRoot = dest.Root, Direction = plan.Direction
            };
            var folder = store.TransactionPath(transaction.Id);
            var touched = new List<TransactionItem>();
            // Stage and verify all originals and replacements before changing any repository file.
            foreach (var row in selection)
            {
                var item = new TransactionItem
                {
                    RelativePath = row.RelativePath, BeforeHash = row.DestinationHash,
                    AfterHash = row.MergedFile != null ? row.MergedHash : row.SourceHash,
                    PreviousBaseHash = baseline.GetValueOrDefault(row.RelativePath)
                };
                if (row.MergedFile != null && item.AfterHash == null) throw new InvalidOperationException("Invalid merge result.");
                string from = SafeFiles.Resolve(source.Src, row.RelativePath);
                string to = SafeFiles.Resolve(dest.Src, row.RelativePath);
                SafeFiles.RequireHash(from, row.SourceHash);
                SafeFiles.RequireHash(to, item.BeforeHash);
                if (item.BeforeHash != null)
                    SafeFiles.CopyVerified(to, ItemPath(folder, "before", item), item.BeforeHash, false);
                if (item.AfterHash != null)
                    SafeFiles.CopyVerified(row.MergedFile ?? from, ItemPath(folder, "after", item), item.AfterHash, false);
                transaction.Items.Add(item);
            }
            store.SaveTransaction(transaction);
            try
            {
                foreach (var item in transaction.Items)
                {
                    var path = SafeFiles.Resolve(dest.Src, item.RelativePath);
                    SafeFiles.RequireHash(path, item.BeforeHash);
                    SafeFiles.RequireHash(SafeFiles.Resolve(source.Src, item.RelativePath),
                        selection.First(r => r.RelativePath == item.RelativePath).SourceHash);
                    touched.Add(item);
                    WriteState(path, ItemPath(folder, "after", item), item.BeforeHash, item.AfterHash);
                }
                foreach (var item in transaction.Items)
                {
                    string? sourceHash = SafeFiles.HashIfFile(SafeFiles.Resolve(source.Src, item.RelativePath));
                    if (sourceHash != item.AfterHash) continue;
                    if (sourceHash == null) baseline.Remove(item.RelativePath);
                    else
                    {
                        StoreObject(ItemPath(folder, "after", item), sourceHash);
                        baseline[item.RelativePath] = sourceHash;
                    }
                }
                store.SaveBaseline(pair.Key, baseline);
                transaction.Status = "Applied";
                store.SaveTransaction(transaction);
                return transaction;
            }
            catch (Exception e)
            {
                var failures = new List<string>();
                foreach (var item in touched.AsEnumerable().Reverse())
                {
                    try { RestoreItem(dest.Src, folder, item, true); }
                    catch (Exception error) { failures.Add(error.Message); }
                }
                try { RestoreBaseline(transaction); }
                catch (Exception error) { failures.Add(error.Message); }
                transaction.Status = failures.Count == 0 ? "RolledBack" : "NeedsRecovery";
                store.SaveTransaction(transaction);
                throw new IOException("Synchronization failed. " + transaction.Status + ". Backup: " + folder +
                    "\n" + e.Message + "\n" + string.Join("\n", failures), e);
            }
        });
    }

    private static string ItemPath(string folder, string part, TransactionItem item) =>
        SafeFiles.Resolve(Path.Combine(folder, part), item.RelativePath);

    private static void WriteState(string destination, string snapshot, string? before, string? after)
    {
        SafeFiles.RequireHash(destination, before);
        if (before == after) return;
        if (after == null) File.Delete(destination);
        else SafeFiles.CopyVerified(snapshot, destination, after, before != null);
        SafeFiles.RequireHash(destination, after);
    }

    private static void RestoreItem(string src, string folder, TransactionItem item, bool allowAlreadyRestored)
    {
        string path = SafeFiles.Resolve(src, item.RelativePath);
        string? actual = SafeFiles.HashIfFile(path);
        if (allowAlreadyRestored && actual == item.BeforeHash) return;
        if (actual != item.AfterHash) throw new IOException("Cannot restore a file changed after synchronization: " + path);
        WriteState(path, ItemPath(folder, "before", item), item.AfterHash, item.BeforeHash);
    }

    private void RestoreBaseline(SyncTransaction transaction)
    {
        var baseline = store.LoadBaseline(transaction.PairKey);
        foreach (var item in transaction.Items)
            if (item.PreviousBaseHash == null) baseline.Remove(item.RelativePath);
            else baseline[item.RelativePath] = item.PreviousBaseHash;
        store.SaveBaseline(transaction.PairKey, baseline);
    }

    private static bool SameRoots(SyncTransaction t, PairState pair) =>
        SafeFiles.Same(t.GitHubRoot, pair.GitHub.Root) && SafeFiles.Same(t.AzureRoot, pair.Azure.Root);

    public async Task<SyncTransaction> UndoLastAsync(ProjectProfile profile)
    {
        var pair = await ReadPair(profile);
        return await Task.Run(() =>
        {
            var transaction = store.History().FirstOrDefault(t => SameRoots(t, pair) &&
                t.Status is "Applied" or "Prepared" or "NeedsRecovery" or "Undoing")
                ?? throw new InvalidOperationException("There is no transaction to undo for these repositories.");
            if (transaction.PairKey != pair.Key) throw new InvalidOperationException("Switch both repositories back to the branches used by the last transaction.");
            var dest = transaction.Direction == SyncDirection.GitHubToAzure ? pair.Azure : pair.GitHub;
            if (!SafeFiles.Same(dest.Root, transaction.DestinationRoot)) throw new InvalidDataException("Invalid destination in transaction.");
            string folder = store.TransactionPath(transaction.Id);
            bool recovering = transaction.Status != "Applied";
            // Validate every destination and original snapshot before restoring any file.
            foreach (var item in transaction.Items)
            {
                string path = SafeFiles.Resolve(dest.Src, item.RelativePath);
                string? current = SafeFiles.HashIfFile(path);
                if (current != item.AfterHash && !(recovering && current == item.BeforeHash))
                    throw new IOException("Undo refused: destination changed after synchronization: " + path);
                if (item.BeforeHash != null)
                    SafeFiles.RequireHash(ItemPath(folder, "before", item), item.BeforeHash);
            }
            transaction.Status = "Undoing";
            store.SaveTransaction(transaction);
            try
            {
                foreach (var item in transaction.Items.AsEnumerable().Reverse())
                    RestoreItem(dest.Src, folder, item, true);
                RestoreBaseline(transaction);
                transaction.Status = "Undone";
                store.SaveTransaction(transaction);
                return transaction;
            }
            catch
            {
                transaction.Status = "NeedsRecovery";
                store.SaveTransaction(transaction);
                throw;
            }
        });
    }
}
