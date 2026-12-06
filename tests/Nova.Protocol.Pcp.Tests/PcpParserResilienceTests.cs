using System.Buffers;
using System.Buffers.Binary;

namespace PeerCast.Nova.Protocol.Pcp.Tests;

public sealed class PcpParserResilienceTests
{
    [Fact]
    public void FuzzBytes_NeverThrowsUnhandledExceptionAcrossSingleAndMultiSegmentSequences()
    {
        var random = new Random(20261206);
        var limits = new PcpProtocolLimits
        {
            MaxContentLength = 256,
            MaxChildCount = 32,
            MaxNestingDepth = 6,
        };

        for (var iteration = 0; iteration < 500; iteration++)
        {
            var length = random.Next(0, 513);
            var buffer = new byte[length];
            random.NextBytes(buffer);

            // 単一セグメントでの TryRead 検証
            var singleReader = new SequenceReader<byte>(new ReadOnlySequence<byte>(buffer));
            var readOk = PcpAtomTreeCodec.TryRead(ref singleReader, limits, out var atom, out var error);
            if (readOk)
            {
                Assert.NotNull(atom);
                Assert.Equal(PcpParseError.None, error);
            }
            else
            {
                Assert.NotEqual(PcpParseError.None, error);
                Assert.Equal(0, singleReader.Consumed);
            }

            // ランダム分割マルチセグメントでの PcpAtomDecoder 検証
            var sequence = SplitRandomly(buffer, random);
            var decoder = new PcpAtomDecoder(limits);
            var sink = new CollectingPcpAtomSink();
            var result = decoder.Decode(sequence, isFinalBlock: true, sink);
            Assert.True(Enum.IsDefined(result.Status));
            if (result.Status == PcpDecodeStatus.ProtocolError)
            {
                Assert.NotEqual(PcpParseError.None, result.Error);
            }
        }
    }

    [Fact]
    public void RoundTripProperty_RandomTreesSurviveOneByteAndRandomSegmentation()
    {
        var random = new Random(20261207);
        var limits = new PcpProtocolLimits
        {
            MaxContentLength = 4096,
            MaxChildCount = 32,
            MaxNestingDepth = 6,
        };

        for (var iteration = 0; iteration < 100; iteration++)
        {
            var original = CreateRandomAtom(random, depth: 0, maxDepth: 4);
            var writer = new ArrayBufferWriter<byte>();
            PcpAtomTreeCodec.Write(writer, original, limits);
            var bytes = writer.WrittenSpan.ToArray();

            // 1バイト単位セグメントで復元
            var oneByteSeq = SplitFixedSize(bytes, chunkSize: 1);
            var reader = new SequenceReader<byte>(oneByteSeq);
            Assert.True(PcpAtomTreeCodec.TryRead(ref reader, limits, out var decoded, out var error));
            Assert.Equal(PcpParseError.None, error);
            Assert.Equal(bytes.Length, reader.Consumed);
            AssertAtomsEqual(original, decoded);

            // ランダム分割セグメントでインクリメンタルデコード完走
            var randomSeq = SplitRandomly(bytes, random);
            var decoder = new PcpAtomDecoder(limits);
            var sink = new CollectingPcpAtomSink();
            var decodeResult = decoder.Decode(randomSeq, isFinalBlock: true, sink);
            Assert.Equal(PcpDecodeStatus.Completed, decodeResult.Status);
            Assert.Equal(bytes.Length, decoder.ConsumedByteCount);
            Assert.Equal(0, decoder.OpenParentCount);

            // 途中切断では NeedMoreData となり SequenceReader を進めない
            if (bytes.Length > 1)
            {
                var truncated = new ReadOnlySequence<byte>(bytes, 0, bytes.Length - 1);
                var truncatedReader = new SequenceReader<byte>(truncated);
                Assert.False(PcpAtomTreeCodec.TryRead(ref truncatedReader, limits, out _, out var truncatedError));
                Assert.Equal(PcpParseError.NeedMoreData, truncatedError);
                Assert.Equal(0, truncatedReader.Consumed);
            }
        }
    }

    [Fact]
    public void Limits_ExactBoundarySucceedsAndPlusOneRejectsWithSpecificError()
    {
        var limits = new PcpProtocolLimits
        {
            MaxContentLength = 8,
            MaxChildCount = 3,
            MaxNestingDepth = 3,
        };

        // 1. ContentLength 境界 (8 OK / 9 NG)
        var leafOk = SerializeSingleAtom(PcpAtom.Leaf(PcpAtomName.FromAscii("dat"), new byte[8]), limits);
        AssertTryReadSuccess(leafOk, limits);

        var leafTooLarge = BuildLeafFrame(PcpAtomName.FromAscii("dat"), new byte[9]);
        AssertTryReadError(leafTooLarge, limits, PcpParseError.ContentLengthLimitExceeded);

        // 2. ChildCount 境界 (3 OK / 4 NG)
        var parentOk = SerializeSingleAtom(
            PcpAtom.Parent(
                PcpAtomName.FromAscii("par"),
                PcpAtom.Leaf(PcpAtomName.FromAscii("a"), [1]),
                PcpAtom.Leaf(PcpAtomName.FromAscii("b"), [2]),
                PcpAtom.Leaf(PcpAtomName.FromAscii("c"), [3])),
            limits);
        AssertTryReadSuccess(parentOk, limits);

        var parentTooManyChildren = BuildParentHeaderOnly(PcpAtomName.FromAscii("par"), childCount: 4);
        AssertTryReadError(parentTooManyChildren, limits, PcpParseError.ChildCountLimitExceeded);

        // 3. NestingDepth 境界 (Parent 3 階層 OK / Parent 4 階層 NG)
        var depthOk = SerializeSingleAtom(
            PcpAtom.Parent(
                PcpAtomName.FromAscii("p1"),
                PcpAtom.Parent(
                    PcpAtomName.FromAscii("p2"),
                    PcpAtom.Parent(
                        PcpAtomName.FromAscii("p3"),
                        PcpAtom.Leaf(PcpAtomName.FromAscii("lf"), [42])))),
            limits);
        AssertTryReadSuccess(depthOk, limits);

        var depthExceeded = SerializeSingleAtom(
            PcpAtom.Parent(
                PcpAtomName.FromAscii("p1"),
                PcpAtom.Parent(
                    PcpAtomName.FromAscii("p2"),
                    PcpAtom.Parent(
                        PcpAtomName.FromAscii("p3"),
                        PcpAtom.Parent(
                            PcpAtomName.FromAscii("p4"),
                            PcpAtom.Leaf(PcpAtomName.FromAscii("lf"), [42]))))),
            new PcpProtocolLimits { MaxNestingDepth = 10 });
        AssertTryReadError(depthExceeded, limits, PcpParseError.NestingDepthLimitExceeded);
    }

    private static void AssertTryReadSuccess(byte[] bytes, PcpProtocolLimits limits)
    {
        var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>(bytes));
        Assert.True(PcpAtomTreeCodec.TryRead(ref reader, limits, out _, out var error));
        Assert.Equal(PcpParseError.None, error);
    }

    private static void AssertTryReadError(byte[] bytes, PcpProtocolLimits limits, PcpParseError expectedError)
    {
        var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>(bytes));
        Assert.False(PcpAtomTreeCodec.TryRead(ref reader, limits, out _, out var error));
        Assert.Equal(expectedError, error);
        Assert.Equal(0, reader.Consumed);
    }

    private static byte[] SerializeSingleAtom(PcpAtom atom, PcpProtocolLimits limits)
    {
        var writer = new ArrayBufferWriter<byte>();
        PcpAtomTreeCodec.Write(writer, atom, limits);
        return writer.WrittenSpan.ToArray();
    }

    private static byte[] BuildLeafFrame(PcpAtomName name, byte[] payload)
    {
        var bytes = new byte[8 + payload.Length];
        bytes[0] = name.Byte0;
        bytes[1] = name.Byte1;
        bytes[2] = name.Byte2;
        bytes[3] = name.Byte3;
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4, 4), (uint)payload.Length);
        payload.CopyTo(bytes, 8);
        return bytes;
    }

    private static byte[] BuildParentHeaderOnly(PcpAtomName name, uint childCount)
    {
        var bytes = new byte[8];
        bytes[0] = name.Byte0;
        bytes[1] = name.Byte1;
        bytes[2] = name.Byte2;
        bytes[3] = name.Byte3;
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4, 4), childCount | 0x8000_0000u);
        return bytes;
    }

    private static PcpAtom CreateRandomAtom(Random random, int depth, int maxDepth)
    {
        var name = RandomAtomName(random);
        if (depth >= maxDepth || random.Next(0, 2) == 0)
        {
            var payload = new byte[random.Next(0, 32)];
            random.NextBytes(payload);
            return PcpAtom.Leaf(name, payload);
        }

        var childCount = random.Next(0, 5);
        var children = new PcpAtom[childCount];
        for (var i = 0; i < childCount; i++)
        {
            children[i] = CreateRandomAtom(random, depth + 1, maxDepth);
        }

        return PcpAtom.Parent(name, children);
    }

    private static PcpAtomName RandomAtomName(Random random)
    {
        var length = random.Next(1, 5);
        Span<char> chars = stackalloc char[length];
        for (var i = 0; i < length; i++)
        {
            chars[i] = (char)random.Next('a', 'z' + 1);
        }

        return PcpAtomName.FromAscii(new string(chars));
    }

    private static void AssertAtomsEqual(PcpAtom expected, PcpAtom actual)
    {
        Assert.Equal(expected.Name, actual.Name);
        Assert.Equal(expected.IsParent, actual.IsParent);
        if (expected.IsParent)
        {
            Assert.Equal(expected.Children.Count, actual.Children.Count);
            for (var i = 0; i < expected.Children.Count; i++)
            {
                AssertAtomsEqual(expected.Children[i], actual.Children[i]);
            }
        }
        else
        {
            Assert.Equal(expected.Content.ToArray(), actual.Content.ToArray());
        }
    }

    private static ReadOnlySequence<byte> SplitFixedSize(byte[] data, int chunkSize)
    {
        if (data.Length == 0)
        {
            return ReadOnlySequence<byte>.Empty;
        }

        Segment? first = null;
        Segment? last = null;
        for (var offset = 0; offset < data.Length; offset += chunkSize)
        {
            var len = Math.Min(chunkSize, data.Length - offset);
            var seg = new Segment(data.AsMemory(offset, len));
            if (first is null)
            {
                first = seg;
                last = seg;
            }
            else
            {
                last = last!.Append(seg);
            }
        }

        return new ReadOnlySequence<byte>(first!, 0, last!, last!.Memory.Length);
    }

    private static ReadOnlySequence<byte> SplitRandomly(byte[] data, Random random)
    {
        if (data.Length == 0)
        {
            return ReadOnlySequence<byte>.Empty;
        }

        Segment? first = null;
        Segment? last = null;
        var offset = 0;
        while (offset < data.Length)
        {
            var remaining = data.Length - offset;
            var len = random.Next(1, Math.Min(remaining, 17) + 1);
            var seg = new Segment(data.AsMemory(offset, len));
            if (first is null)
            {
                first = seg;
                last = seg;
            }
            else
            {
                last = last!.Append(seg);
            }

            offset += len;
        }

        return new ReadOnlySequence<byte>(first!, 0, last!, last!.Memory.Length);
    }

    private sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        public Segment(ReadOnlyMemory<byte> memory)
        {
            Memory = memory;
        }

        public Segment Append(Segment next)
        {
            next.RunningIndex = RunningIndex + Memory.Length;
            Next = next;
            return next;
        }
    }
}
