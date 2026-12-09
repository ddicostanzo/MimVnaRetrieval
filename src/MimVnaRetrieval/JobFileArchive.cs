namespace MimVnaRetrieval;

/// <summary>
/// Moves original job files (which contain MRNs) into the service-only Archive folder (ServiceOptions.ArchivePath).
/// Never overwrites: a name collision gets a unique suffix. Used for rejected files (prefix "rejected_") and for
/// finished jobs (prefix is the job id, zero-padded to at least six digits, and an underscore).
/// </summary>
public static class JobFileArchive
{
    /// <summary>Moves <paramref name="source"/> to <paramref name="archiveDir"/> as "{prefix}{name}" and returns the new path.</summary>
    /// <param name="source">Full path of the file to move; only its file name is kept.</param>
    /// <param name="archiveDir">The Archive folder. It must already exist; keep it on the same volume as the source so the move is an atomic rename.</param>
    /// <param name="prefix">Text put in front of the original file name, for example "rejected_".</param>
    /// <returns>The full path the file now has. If "{prefix}{name}" already exists, the name becomes "{prefix}{name without extension}_{32 hex digits}{extension}" instead.</returns>
    /// <exception cref="IOException">The target appeared between the existence check and the move; the file is never overwritten and stays at <paramref name="source"/>.</exception>
    public static string Move(string source, string archiveDir, string prefix)
    {
        var name = Path.GetFileName(source);
        var target = Path.Combine(archiveDir, prefix + name);
        if (File.Exists(target))
            target = Path.Combine(archiveDir, $"{prefix}{Path.GetFileNameWithoutExtension(name)}_{Guid.NewGuid():N}{Path.GetExtension(name)}");
        File.Move(source, target, overwrite: false);
        return target;
    }
}
