namespace PersonalFinanceTracker.Core;

internal sealed class WorkspaceContext
{
    private WorkspaceRecord _selected = new(WorkspaceSchemaMigrator.DefaultWorkspaceId, "Kişisel Finanslarım", WorkspaceType.Personal, DateTime.UtcNow);

    internal event Action? Changed;
    internal WorkspaceRecord Selected => _selected;
    internal int WorkspaceId => _selected.Id;
    internal bool IsWorkspaceFeatureEnabled { get; private set; }

    internal void Load(WorkspaceCatalog catalog)
    {
        IsWorkspaceFeatureEnabled = catalog.IsWorkspaceFeatureEnabled;
        if (catalog.Workspaces.Count > 0)
            _selected = catalog.Workspaces.FirstOrDefault(workspace => workspace.Id == _selected.Id) ?? catalog.Workspaces[0];
        Changed?.Invoke();
    }

    internal void Select(WorkspaceRecord workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        if (_selected.Id == workspace.Id)
        {
            _selected = workspace;
            return;
        }
        _selected = workspace;
        Changed?.Invoke();
    }
}
