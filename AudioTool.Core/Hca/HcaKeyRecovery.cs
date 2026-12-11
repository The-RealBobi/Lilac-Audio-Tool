using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Numerics;

namespace Level5.AudioTool.Core.Hca;

internal static class HcaKeyRecovery
{
    private const int DiscoveryWindows = 4;
    private const int MaximumWindow = 48;
    private const int MinimumWindow = 16;
    private const int SampledBlocks = 8;
    private const int RequiredEvidence = 4;
    private const int LayoutLimit = 128;
    private const int BeamLimit = 256;
    private const int WorkerLimit = 4;
    internal const ulong KeyMask = (1UL << 56) - 1;
    private static readonly byte[][] Rows = CreateRows();
    private static readonly SearchProfile SampleProfile = CreateModel(SearchPrior.Sample);
    private static readonly Lazy<SearchProfile> SpectralProfile = new(() => CreateModel(SearchPrior.Spectral));
    private static readonly Lazy<SearchProfile> PaddingProfile = new(() => CreateModel(SearchPrior.Padding));

    private static readonly Lazy<SearchProfile> BroadProfile = new(() => CreateModel(SearchPrior.Broad));
    private static readonly ushort[] CrcTable = CreateCrcTable();

    internal static ulong? TryRecover(byte[] file, CancellationToken token)
    {
        if (ReadGeometry(file) is not { } geometry)
            return null;

        ulong? seed = SearchInitialWindows(file, geometry, token) ?? SearchEntireFile(file, geometry, token);
        return seed is null or KeyMask ? null : seed + 1;
    }

    private static ulong? SearchInitialWindows(byte[] file, Geometry geometry, CancellationToken token)
    {
        int start = geometry.BlockCount >= 100 ? 12 : 0;
        int stride = (geometry.BlockCount - start) / (DiscoveryWindows + 1);
        int width = Math.Min(stride, MaximumWindow);
        if (width < MinimumWindow)
            return null;

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(4));
        var options = SearchOptions(budget.Token);
        var votes = new Dictionary<ulong, int>();
        var windows = new byte[DiscoveryWindows + 1][][];
        try
        {
            for (int i = 0; i < windows.Length; i++)
            {
                options.CancellationToken.ThrowIfCancellationRequested();
                byte[][]? window = ReadWindow(file, geometry.HeaderSize + (start + i * stride) * geometry.BlockSize,
                    width, geometry.BlockSize);
                if (window is null)
                    return null;
                windows[i] = window;
            }

            CollectVotes(windows, geometry.Profile, SampleProfile, options, votes);
            ulong? match = FindVerifiedSeed(windows, geometry.Profile, votes);
            if (match is null)
            {
                CollectVotes(windows, geometry.Profile, SpectralProfile.Value, options, votes);
                match = FindVerifiedSeed(windows, geometry.Profile, votes);
            }
            if (match is null)
            {
                CollectVotes(windows, geometry.Profile, PaddingProfile.Value, options, votes);
                match = FindVerifiedSeed(windows, geometry.Profile, votes);
            }
            if (match is null)
            {
                CollectVotes(windows, geometry.Profile, BroadProfile.Value, options, votes);
                match = FindVerifiedSeed(windows, geometry.Profile, votes);
            }
            return match;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return null;
        }
    }

    private static Geometry? ReadGeometry(byte[] file)
    {
        if (!HcaHeader.UsesExternalKey(file))
            return null;
        int headerSize = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(6));
        if (headerSize < 42)
            return null;
        ReadOnlySpan<byte> header = file.AsSpan(0, headerSize);
        HcaFrameCheck? profile = HcaFrameCheck.ReadProfile(header);
        if (profile is null || HcaCrc(header) != 0)
            return null;
        int blockSize = BinaryPrimitives.ReadUInt16BigEndian(header[28..]);
        uint declaredBlocks = BinaryPrimitives.ReadUInt32BigEndian(header[16..]);
        if (blockSize < SampleProfile.Fine.Length + 4 || declaredBlocks > (file.Length - headerSize) / blockSize)
            return null;
        return new Geometry(headerSize, blockSize, (int)declaredBlocks, profile.Value);
    }

    private static ParallelOptions SearchOptions(CancellationToken token) => new()
    {
        CancellationToken = token,
        MaxDegreeOfParallelism = Math.Min(WorkerLimit, Environment.ProcessorCount)
    };

    private static ulong? SearchEntireFile(byte[] file, Geometry geometry, CancellationToken token)
    {
        if (geometry.BlockCount < 3 * RequiredEvidence)
            return null;

        // The partitions cover every declared block. One informative partition
        // is held out of the search and used only to validate its candidates.
        int partitionCount = Math.Clamp(geometry.BlockCount / MaximumWindow, 3, 12);
        var windows = new FullWindow[partitionCount];
        SearchProfile padding = PaddingProfile.Value;
        int positions = padding.Fine.Length;
        for (int i = 0; i < partitionCount; i++)
        {
            int start = (int)((long)geometry.BlockCount * i / partitionCount);
            int end = (int)((long)geometry.BlockCount * (i + 1) / partitionCount);
            var histogram = new int[positions * 256];
            var samples = new byte[]?[SampledBlocks];
            int informative = 0;
            for (int frame = start; frame < end; frame++)
            {
                token.ThrowIfCancellationRequested();
                ReadOnlySpan<byte> block = BlockAt(file, geometry, frame);
                if (!ValidTransport(block))
                    return null;
                if (!block[2..^2].ContainsAnyExcept((byte)0))
                    continue;

                informative++;
                AddObservation(histogram, block, padding.PaddingIndex);
                int slot = (int)((long)(frame - start) * SampledBlocks / (end - start));
                samples[slot] ??= block.ToArray();
            }

            // In a sparse partition the evenly spaced probes can contain fewer
            // useful blocks than the histogram. Fill the missing probes locally.
            if (informative >= RequiredEvidence && samples.Count(sample => sample is not null) < RequiredEvidence)
            {
                var extra = new List<byte[]>(RequiredEvidence);
                for (int frame = start; frame < end && extra.Count < RequiredEvidence; frame++)
                {
                    ReadOnlySpan<byte> block = BlockAt(file, geometry, frame);
                    if (block[2..^2].ContainsAnyExcept((byte)0))
                        extra.Add(block.ToArray());
                }
                samples = extra.ToArray();
            }
            windows[i] = new FullWindow(histogram, samples.OfType<byte[]>().ToArray());
        }

        int reserved = Array.FindLastIndex(windows, window => window.Probes.Length >= RequiredEvidence);
        if (reserved < 0 || windows.Count(window => window.Probes.Length >= RequiredEvidence) < 3)
            return null;

        var options = SearchOptions(token);
        var votes = new Dictionary<ulong, int>();
        foreach (SearchProfile prior in new[] { padding, BroadProfile.Value })
        {
            for (int i = 0; i < windows.Length; i++)
            {
                var window = windows[i];
                if (i == reserved || window.Probes.Length < RequiredEvidence)
                    continue;
                foreach (ulong seed in SearchWindow(window.Histogram, window.Probes, geometry.Profile, prior, options))
                    votes[seed] = votes.GetValueOrDefault(seed) | (1 << i);
            }
        }

        ulong? match = null;
        Span<byte> table = stackalloc byte[256];
        foreach (var (seed, supported) in votes.OrderByDescending(candidate => BitOperations.PopCount((uint)candidate.Value)))
        {
            if (seed == KeyMask || BitOperations.PopCount((uint)supported) < 2)
                continue;
            FillCipherTable(seed, table);
            if (!Matches(windows[reserved].Probes, geometry.Profile, table) ||
                !ValidateEveryBlock(file, geometry, table, token))
                continue;
            if (match is not null)
                return null;
            match = seed;
        }
        return match;
    }

    // The full scan already checked every block CRC. Here each block must also
    // unpack and satisfy its padding constraints under the proposed key.
    private static bool ValidateEveryBlock(byte[] file, Geometry geometry, ReadOnlySpan<byte> table, CancellationToken token)
    {
        for (int frame = 0; frame < geometry.BlockCount; frame++)
        {
            token.ThrowIfCancellationRequested();
            if (geometry.Profile.Evaluate(BlockAt(file, geometry, frame), table) < 0)
                return false;
        }
        return true;
    }

    internal static ulong? FindSharedKey(byte[] file, IEnumerable<ulong> candidates, CancellationToken token)
    {
        if (ReadGeometry(file) is not { } geometry)
            return null;

        ulong? match = null;
        Span<byte> table = stackalloc byte[256];
        foreach (ulong key in candidates)
        {
            token.ThrowIfCancellationRequested();
            FillCipherTable(key - 1, table);
            int evidence = 0;
            int frame = 0;
            for (; frame < geometry.BlockCount; frame++)
            {
                token.ThrowIfCancellationRequested();
                ReadOnlySpan<byte> block = BlockAt(file, geometry, frame);
                if (!ValidTransport(block))
                    return null;
                int status = geometry.Profile.Evaluate(block, table);
                if (status < 0)
                    break;
                evidence += status;
            }

            if (frame != geometry.BlockCount || evidence < RequiredEvidence)
                continue;
            if (match is not null)
                return null;
            match = key;
        }
        return match;
    }

    internal static bool ValidateCachedKey(byte[] file, ulong key, CancellationToken token)
    {
        if (key is 0 or > KeyMask || ReadGeometry(file) is not { } geometry)
            return false;

        Span<byte> table = stackalloc byte[256];
        FillCipherTable(key - 1, table);
        const int probes = 48;
        int evidence = 0;
        for (int i = 0; i < Math.Min(probes, geometry.BlockCount); i++)
        {
            token.ThrowIfCancellationRequested();
            int frame = (int)((long)i * geometry.BlockCount / Math.Min(probes, geometry.BlockCount));
            ReadOnlySpan<byte> block = BlockAt(file, geometry, frame);
            if (!ValidTransport(block))
                return false;
            int status = geometry.Profile.Evaluate(block, table);
            if (status < 0)
                return false;
            evidence += status;
        }
        if (evidence >= RequiredEvidence)
            return true;

        // Sparse files can leave the evenly distributed probes in the silence.
        // Count fresh evidence so a block seen in both passes never counts twice.
        evidence = 0;
        for (int frame = 0; frame < geometry.BlockCount; frame++)
        {
            token.ThrowIfCancellationRequested();
            ReadOnlySpan<byte> block = BlockAt(file, geometry, frame);
            if (!ValidTransport(block))
                return false;
            int status = geometry.Profile.Evaluate(block, table);
            if (status < 0)
                return false;
            evidence += status;
            if (evidence >= RequiredEvidence)
                return true;
        }
        return false;
    }

    private static ReadOnlySpan<byte> BlockAt(byte[] file, Geometry geometry, int frame) =>
        file.AsSpan(geometry.HeaderSize + frame * geometry.BlockSize, geometry.BlockSize);

    private static bool ValidTransport(ReadOnlySpan<byte> block) =>
        block[0] == 255 && block[1] == 255 && HcaCrc(block) == 0;

    private readonly record struct Geometry(int HeaderSize, int BlockSize, int BlockCount, HcaFrameCheck Profile);
    private sealed record FullWindow(int[] Histogram, byte[][] Probes);

    private static void CollectVotes(byte[][][] windows, HcaFrameCheck profile, SearchProfile model,
        ParallelOptions options, Dictionary<ulong, int> votes)
    {
        for (int i = 0; i < DiscoveryWindows; i++)
        {
            if (windows[i].Length < RequiredEvidence)
                continue;
            foreach (ulong seed in SearchWindow(windows[i], profile, model, options))
                votes[seed] = votes.GetValueOrDefault(seed) | (1 << i);
        }
    }

    private static ulong? FindVerifiedSeed(byte[][][] windows, HcaFrameCheck profile, Dictionary<ulong, int> votes)
    {
        ulong? match = null;
        var table = new byte[256];
        foreach (var (seed, positions) in votes)
        {
            if (BitOperations.PopCount((uint)positions) < 2)
                continue;
            FillCipherTable(seed, table);
            // The final window is reserved. A cipher rejected by any informative
            // discovery window cannot be rescued by an alternate ranking model.
            if (!Matches(windows[^1], profile, table) || windows.Take(DiscoveryWindows).Any(window =>
                window.Length >= RequiredEvidence && !Matches(window, profile, table)))
                continue;
            if (match is not null)
                return null;
            match = seed;
        }
        return match;
    }

    private static byte[][]? ReadWindow(byte[] file, int offset, int width, int blockSize)
    {
        var informative = new List<byte[]>(width);
        for (int i = 0; i < width; i++)
        {
            ReadOnlySpan<byte> block = file.AsSpan(offset + i * blockSize, blockSize);
            if (!ValidTransport(block))
                return null;
            if (block[2..^2].ContainsAnyExcept((byte)0))
                informative.Add(block.ToArray());
        }
        return informative.ToArray();
    }

    private static IEnumerable<ulong> SearchWindow(byte[][] blocks, HcaFrameCheck profile, SearchProfile model, ParallelOptions options)
    {
        var histogram = new int[model.Fine.Length * 256];
        foreach (byte[] block in blocks)
            AddObservation(histogram, block, model.PaddingIndex);

        int sampleCount = Math.Min(SampledBlocks, blocks.Length);
        byte[][] check = Enumerable.Range(0, sampleCount).Select(i => blocks[i * blocks.Length / sampleCount]).ToArray();
        return SearchWindow(histogram, check, profile, model, options);
    }

    private static IEnumerable<ulong> SearchWindow(int[] histogram, byte[][] check, HcaFrameCheck profile,
        SearchProfile model, ParallelOptions options)
    {
        var (fine, coarse, observed) = BuildScores(histogram, model);
        if (observed.Length == 0)
            return [];

        var layouts = new Layout[256 * 256];
        Parallel.For(0, 256, options, high =>
        {
            byte[] upper = Rows[high];
            int zeroRow = Array.IndexOf(upper, (byte)0);
            int endRow = Array.IndexOf(upper, (byte)15);
            for (int i = 0; i < 256; i++)
            {
                // 241 is the multiplicative inverse of the shuffle step 17 modulo 256.
                int zero = (241 * (16 * zeroRow + (i >> 4)) - 1) & 255;
                int end = (241 * (16 * endRow + (i & 15)) - 1) & 255;
                var layout = new Layout(high, zero, end, 0);
                float score = 0;
                foreach (int value in observed)
                    score += coarse[value * 16 + upper[layout.Coordinate(value) >> 4]];
                layouts[high * 256 + i] = layout with { Score = score };
            }
        });
        Array.Sort(layouts, static (a, b) => b.Score.CompareTo(a.Score));

        var matches = new ConcurrentDictionary<ulong, byte>();
        Parallel.For(0, LayoutLimit, options, index =>
        {
            Layout layout = layouts[index];
            float[] costs = ScoreColumns(layout, fine, observed);
            var beam = new PriorityQueue<Node, float>();
            beam.Enqueue(new Node((ulong)layout.High, 0), 0);
            for (int keyByte = 1; keyByte <= 6; keyByte++)
            {
                options.CancellationToken.ThrowIfCancellationRequested();
                beam = Extend(beam, costs, keyByte);
            }

            Span<byte> table = stackalloc byte[256];
            foreach (var item in beam.UnorderedItems)
            {
                options.CancellationToken.ThrowIfCancellationRequested();
                FillCipherTable(item.Element.Key, table);
                if (Matches(check, profile, table))
                    matches.TryAdd(item.Element.Key, 0);
            }
        });
        return matches.Keys;
    }

    private static float[] ScoreColumns(Layout layout, float[] fine, int[] observed)
    {
        var costs = new float[16 * 256];
        byte[] upper = Rows[layout.High];
        foreach (int encrypted in observed)
        {
            int raw = layout.Coordinate(encrypted);
            int row = raw >> 4;
            int column = raw & 15;
            int plainHigh = upper[row] << 4;
            for (int seed = 0; seed < 256; seed++)
                costs[row * 256 + seed] += fine[encrypted * 256 + plainHigh + Rows[seed][column]];
        }

        int zero = ((layout.Zero + 1) * 17) & 255;
        int end = ((layout.End + 1) * 17) & 255;
        for (int seed = 0; seed < 256; seed++)
        {
            if (Rows[seed][zero & 15] != 0)
                costs[(zero >> 4) * 256 + seed] = float.NegativeInfinity;
            if (Rows[seed][end & 15] != 15)
                costs[(end >> 4) * 256 + seed] = float.NegativeInfinity;
        }
        return costs;
    }

    private static PriorityQueue<Node, float> Extend(PriorityQueue<Node, float> beam, float[] costs, int keyByte)
    {
        var next = new PriorityQueue<Node, float>(BeamLimit);
        foreach (var item in beam.UnorderedItems)
        {
            Node node = item.Element;
            int previous = (byte)(node.Key >> (8 * (keyByte - 1)));
            int first = (byte)(node.Key >> 8);
            for (int value = 0; value < 256; value++)
            {
                float score = node.Score + costs[(keyByte - 1) * 3 * 256 + value];
                int xor = previous ^ value;
                if (keyByte is >= 2 and <= 5)
                    score += costs[((keyByte - 1) * 3 + 1) * 256 + xor];
                if (keyByte >= 3)
                    score += costs[((keyByte - 2) * 3 - 1) * 256 + xor];
                if (keyByte == 6)
                    score += costs[256 + (first ^ value)] + costs[14 * 256 + (first ^ value)];
                if (float.IsNegativeInfinity(score))
                    continue;

                var candidate = new Node(node.Key | ((ulong)value << (8 * keyByte)), score);
                if (next.Count < BeamLimit)
                    next.Enqueue(candidate, score);
                else
                    next.EnqueueDequeue(candidate, score);
            }
        }
        return next;
    }

    private static void AddObservation(Span<int> histogram, ReadOnlySpan<byte> block, int paddingIndex)
    {
        int prefixLength = paddingIndex >= 0 ? paddingIndex : histogram.Length / 256;
        if (block[4] != 0)
            for (int index = 0; index < prefixLength; index++)
                histogram[index * 256 + block[index + 2]]++;

        if (paddingIndex >= 0)
        {
            // Type 56 maps zero to zero, so this position is available before
            // deciphering. Sync and CRC are outside of the packed audio.
            ReadOnlySpan<byte> payload = block[2..^2];
            int last = payload.LastIndexOfAnyExcept((byte)0);
            if (last >= 0)
                histogram[paddingIndex * 256 + payload[last]]++;
        }
    }

    private static (float[] Fine, float[] Coarse, int[] Observed) BuildScores(int[] histogram, SearchProfile model)
    {
        var fine = new float[256 * 256];
        var coarse = new float[256 * 16];
        var observed = new bool[256];
        for (int position = 0; position < model.Fine.Length; position++)
        {
            for (int value = 1; value < 255; value++)
            {
                int count = histogram[position * 256 + value];
                if (count == 0)
                    continue;
                observed[value] = true;
                for (int decoded = 0; decoded < 256; decoded++)
                    fine[value * 256 + decoded] += count * model.Fine[position][decoded];
                for (int decoded = 0; decoded < 16; decoded++)
                    coarse[value * 16 + decoded] += count * model.Coarse[position][decoded];
            }
        }
        return (fine, coarse, Enumerable.Range(1, 254).Where(value => observed[value]).ToArray());
    }

    private static bool Matches(byte[][] blocks, HcaFrameCheck profile, ReadOnlySpan<byte> table)
    {
        int evidence = 0;
        foreach (byte[] block in blocks)
        {
            int status = profile.Evaluate(block, table);
            if (status < 0)
                return false;
            evidence += status;
        }
        return evidence >= RequiredEvidence;
    }

    private static void FillCipherTable(ulong encoded, Span<byte> table)
    {
        byte h = (byte)encoded, a = (byte)(encoded >> 8), b = (byte)(encoded >> 16),
            c = (byte)(encoded >> 24), d = (byte)(encoded >> 32), e = (byte)(encoded >> 40), f = (byte)(encoded >> 48);
        Span<int> seeds = stackalloc int[16] { a, a ^ f, b ^ c, b, b ^ a, c ^ d, c, c ^ b, d ^ e, d, d ^ c, e ^ f, e, e ^ d, f ^ a, f };
        table[0] = 0;
        table[255] = 255;
        int destination = 1;
        for (int i = 1; i <= 256; i++)
        {
            int position = (i * 17) & 255;
            int row = position >> 4;
            int plain = Rows[h][row] * 16 + Rows[seeds[row]][position & 15];
            if (plain is > 0 and < 255)
                table[destination++] = (byte)plain;
        }
    }

    private static byte[][] CreateRows()
    {
        var rows = new byte[256][];
        for (int seed = 0; seed < rows.Length; seed++)
        {
            byte[] row = new byte[16];
            int value = seed >> 4;
            for (int i = 0; i < row.Length; i++)
            {
                value = (value * (5 + 8 * (seed & 1)) + (seed & 14) + 1) & 15;
                row[i] = (byte)value;
            }
            rows[seed] = row;
        }
        return rows;
    }

    private static SearchProfile CreateModel(SearchPrior prior)
    {
        ReadOnlySpan<ushort> source = HcaRecoveryProfile.Counts;
        int prefixLength = source.Length / 256;
        int paddingIndex = prior is SearchPrior.Padding or SearchPrior.Broad ? prefixLength : -1;
        int length = prefixLength + (paddingIndex >= 0 ? 1 : 0);
        var fine = new float[length][];
        var coarse = new float[length][];
        for (int position = 0; position < length; position++)
        {
            fine[position] = new float[256];
            coarse[position] = new float[16];
            for (int value = 0; value < 256; value++)
            {
                double count;
                if (position == paddingIndex)
                {
                    // A partially used final byte often has low zero bits.
                    // Give them extra weight without excluding either case.
                    int trailingZeros = Math.Min(6, BitOperations.TrailingZeroCount((uint)value));
                    count = 3 * (1 << trailingZeros);
                }
                else if (prior == SearchPrior.Sample)
                {
                    count = source[position * 256 + value];
                }
                else
                {
                    // Packed noise is encoded first and the first channel's scale
                    // mode starts the third byte. Broader curves reduce the bias
                    // of the generated training clips at those positions.
                    count = position switch
                    {
                        0 => prior == SearchPrior.Broad
                            ? 80 * (Bell(value, 28, 17) + Bell(value, 80, 21))
                            : 150 * (Bell(value, 78, 10) + 0.25 * Bell(value, 45, 17)),
                        1 => 3,
                        2 => prior == SearchPrior.Broad
                            ? 70 * (Bell(value, 68, 11) + Bell(value, 116, 20) + 0.5 * Bell(value, 150, 18))
                            : 410 * Bell(value, 123, 7) + (value is >= 70 and < 128 ? 30 : 0),
                        _ => source[position * 256 + value] / 3.0
                    };
                }
                float weight = 1 + (float)count;
                fine[position][value] = MathF.Log(weight);
                coarse[position][value >> 4] += weight;
            }
            for (int value = 0; value < 16; value++)
                coarse[position][value] = MathF.Log(coarse[position][value]);
        }
        return new SearchProfile(fine, coarse, paddingIndex);
    }

    private static double Bell(int value, int center, int width)
    {
        double distance = (double)(value - center) / width;
        return Math.Exp(-distance * distance);
    }

    private enum SearchPrior
    {
        Sample,
        Spectral,
        Padding,
        Broad
    }

    private sealed record SearchProfile(float[][] Fine, float[][] Coarse, int PaddingIndex);

    private static ushort HcaCrc(ReadOnlySpan<byte> bytes)
    {
        ushort crc = 0;
        foreach (byte value in bytes)
            crc = (ushort)((crc << 8) ^ CrcTable[(crc >> 8) ^ value]);
        return crc;
    }

    private static ushort[] CreateCrcTable()
    {
        var table = new ushort[256];
        for (int value = 0; value < table.Length; value++)
        {
            int crc = value << 8;
            for (int bit = 0; bit < 8; bit++)
                crc = ((crc << 1) ^ ((crc & 0x8000) == 0 ? 0 : 0x8005)) & 0xffff;
            table[value] = (ushort)crc;
        }
        return table;
    }

    private readonly record struct Node(ulong Key, float Score);

    private readonly record struct Layout(int High, int Zero, int End, float Score)
    {
        internal int Coordinate(int value)
        {
            int index = value - 1;
            int first = Math.Min(Zero, End);
            int second = Math.Max(Zero, End);
            if (index >= first)
                index++;
            if (index >= second)
                index++;
            return (17 * (index + 1)) & 255;
        }
    }
}
