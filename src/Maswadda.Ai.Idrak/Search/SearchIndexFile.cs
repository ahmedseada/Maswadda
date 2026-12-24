using System.IO.Compression;
using Idrak.Abstraction.Retrieval;
using Idrak.Text.Retrieval;
using Idrak.Text.Retrieval.Abstractions;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak.Search;

/// <summary>The passages of an earlier run with their vectors, and the embedding model that made them.</summary>
internal sealed record SavedPassages(string Model, IReadOnlyList<Chunk> Passages, IReadOnlyList<float[]> Vectors);

/// <summary>
/// The search index on disk: one zip file with Idrak's saved <see cref="RetrievalIndex"/> (the passages' text), Idrak's saved
/// <see cref="VectorIndex"/> (their vectors, which a retrieval index over a leased embedder does not write itself) and the
/// embedding model's id, which Idrak's formats do not record. A missing or unreadable file is an empty one.
/// </summary>
public sealed class SearchIndexFile(string path, ILogger logger)
{
    private const string ModelEntry = "model.txt";
    private const string PassagesEntry = "passages.idx";
    private const string VectorsEntry = "vectors.nsv";

    public bool Exists => File.Exists(path);

    internal SavedPassages? Load()
    {
        if (!Exists)
        {
            return null;
        }

        try
        {
            using ZipArchive zip = ZipFile.OpenRead(path);
            using var model = new StreamReader(Open(zip, ModelEntry));
            using Stream passages = Open(zip, PassagesEntry);
            using Stream vectors = Open(zip, VectorsEntry);
            IReadOnlyList<Chunk> chunks = RetrievalIndex.Load(passages, encoder: null).Chunks;
            VectorIndex index = VectorIndex.Load(vectors);
            return index.Count == chunks.Count
                ? new SavedPassages(model.ReadToEnd(), chunks, [.. chunks.Select(c => index[c.Id])])
                : throw new InvalidDataException($"{chunks.Count} passages but {index.Count} vectors.");
        }
        catch (Exception ex)
        {
            // Any failure, even an absurd length read from damaged bytes, only means the cards are embedded again.
            logger.LogWarning(ex, "The saved search index cannot be read; it will be rebuilt.");
            return null;
        }
    }

    /// <summary>Replaces the file (deletes it when there are no passages); false when the disk refused.</summary>
    internal bool Save(SavedPassages saved)
    {
        string temporary = path + ".tmp";
        try
        {
            if (saved.Passages.Count == 0)
            {
                File.Delete(path);
                return true;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (ZipArchive zip = new(File.Create(temporary), ZipArchiveMode.Create))
            {
                using (var model = new StreamWriter(zip.CreateEntry(ModelEntry).Open()))
                {
                    model.Write(saved.Model);
                }

                using (Stream passages = zip.CreateEntry(PassagesEntry).Open())
                {
                    RetrievalIndex.Create().Add(saved.Passages).Bm25().Build().Save(passages);
                }

                var index = new VectorIndex(saved.Vectors[0].Length, VectorMetric.Cosine);
                index.AddRange(saved.Vectors);
                using Stream vectors = zip.CreateEntry(VectorsEntry, CompressionLevel.Fastest).Open();
                index.Save(vectors);
            }

            File.Move(temporary, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "The search index could not be saved.");
            return false;
        }
    }

    private static Stream Open(ZipArchive zip, string entry) =>
        (zip.GetEntry(entry) ?? throw new InvalidDataException($"The search index has no {entry}.")).Open();
}
