namespace CitraiaAvalonia.Prompts;

/// <summary>A prompt a new copy of the app starts with. They are ordinary saved prompts: edit or delete them freely.</summary>
public sealed record StarterPrompt(string Name, string Description, string Body);

public static class StarterPrompts
{
    public static readonly IReadOnlyList<StarterPrompt> All =
    [
        new("summarise", "Summarise some text",
            "Summarise the text below in a few short paragraphs. Keep the key facts, names and numbers, and say plainly " +
            "if anything is unclear.\n\n{{text}}"),
        new("explain", "Explain a topic simply",
            "Explain {{topic}} to {{audience:someone who is new to it}}. Start with the main idea, then give one everyday " +
            "example, and keep it short."),
        new("review", "Review some code",
            "Review the code below. Point out bugs, unclear parts and anything risky, most important first, and suggest " +
            "a fix for each. Keep any praise brief.\n\n{{code}}"),
        new("reply", "Draft a reply to a message",
            "Draft a reply to the message below. The tone should be {{tone:friendly and professional}}. Keep it short " +
            "and answer every question asked.\n\nMessage:\n{{message}}"),
        new("proofread", "Fix spelling and grammar",
            "Proofread the text below. Correct spelling, grammar and punctuation, but keep my wording and meaning. " +
            "Show the corrected text first, then list what you changed.\n\n{{text}}"),
        new("actions", "List the action points from some notes",
            "Read the notes below and list every action point as a bullet: what needs doing, who owns it if that is " +
            "stated, and any date. Do not invent details.\n\n{{notes}}"),
    ];
}
