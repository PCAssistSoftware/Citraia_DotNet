namespace CitraiaAvalonia.ViewModels;

/// <summary>One entry in a scheduled job's knowledge base drop-down ("None" has an empty id).</summary>
public sealed class JobKnowledgeChoice(string id, string name)
{
    public string Id { get; } = id;

    public string Name { get; } = name;

    public override string ToString() => Name;
}
