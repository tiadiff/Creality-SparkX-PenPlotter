using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

/// <summary>Remembers how far the guided procedure has got, to go on from there when the app is opened again.</summary>
public static class WizardStore
{
    /// <summary>After this time the pen and the sheet are probably no longer as they were left.</summary>
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(12);

    private static readonly MemoryFile<WizardMemory> Memory = new("wizard.json");

    /// <summary>Null when there is nothing to go on with.</summary>
    public static WizardMemory? Load()
    {
        DiskQueue.Finish();
        if (Memory.Read() is not { Passed: not null, Answers: not null } memory) return null;

        TimeSpan age = DateTime.Now - memory.SavedAt;
        return age >= TimeSpan.Zero && age < Lifetime ? memory : null;
    }

    /// <summary>The disk is not waited for: see <see cref="DiskQueue"/>.</summary>
    public static void Save(WizardMemory memory) => DiskQueue.Add(() => Memory.Write(memory));

    public static void Forget() => DiskQueue.Add(Memory.Delete);
}
