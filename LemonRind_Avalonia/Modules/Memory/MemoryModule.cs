using System.ComponentModel;
using Microsoft.Extensions.AI;
using LemonRindAvalonia.Configuration;
using LemonRindAvalonia.Memories;

namespace LemonRindAvalonia.Modules.Memory;

/// <summary>
/// The remember and recall tools: the assistant can save a fact the moment you ask it to remember something (and say
/// so), and look up what it remembers. Facts you simply mention are still picked up after each reply by
/// MemoryService, whether or not this module is on. On unless switched off in Settings.
/// </summary>
public class MemoryModule(AppSettings settings, MemoryService memoryService) : IAssistantModule
{
    public string Name => "Memory";
    public string ConfigKey => "Memory";
    public string Description => "Lets the assistant save a fact as soon as you ask it to remember something, and look up what it remembers (the remember and recall tools). Facts you simply mention are still picked up automatically after each reply.";

    public bool IsEnabled => settings.Modules.Enabled.GetValueOrDefault(ConfigKey, true);

    public Task OnStartupAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task OnShutdownAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public IEnumerable<AITool> GetTools() =>
    [
        AIFunctionFactory.Create(RememberAsync, name: "remember",
            description: "Remember a fact about the user when they explicitly ask you to remember something. " +
                "(Facts they merely mention are picked up automatically afterwards, so do not call this for those.)"),
        AIFunctionFactory.Create(RecallAsync, name: "recall",
            description: "Search what you remember about the user."),
    ];

    private async Task<string> RememberAsync(
        [Description("One short, self-contained sentence about the user, e.g. \"The user prefers metric units.\"")] string fact,
        [Description("True only for core facts (name, role, home town) worth having in every conversation.")] bool alwaysInclude = false,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(fact)) return "Nothing to remember: the fact was empty.";
        return await memoryService.SaveFactAsync(fact, alwaysInclude, cancellationToken)
            ? "Remembered."
            : "I already remember something very similar.";
    }

    private Task<string> RecallAsync(
        [Description("What to look for, e.g. \"favourite food\" or \"where the user lives\".")] string query,
        CancellationToken cancellationToken = default) =>
        memoryService.RecallTextAsync(query, cancellationToken);
}
