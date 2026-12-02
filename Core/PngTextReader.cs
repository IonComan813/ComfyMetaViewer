using System.IO.Compression;
using System.Text;

namespace ComfyMetaViewer.Core;

public sealed record PngTextChunk(string ChunkType, string Keyword, string Text);

/// <summary>
/// 直接读取 PNG 的 tEXt / zTXt / iTXt 文本块。
/// ComfyUI、A1111/Forge、NovelAI 等都把生成信息写在这里。
/// </summary>
public static class PngTextReader
{
    private static readonly byte[] Signature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    public static bool IsPng(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            var buf = new byte[8];
            return fs.Read(buf, 0, 8) == 8 && buf.AsSpan().SequenceEqual(Signature);
        }
        catch
        {
            return false;
        }
    }

    public static List<PngTextChunk> Read(string path, List<string>? warnings = null)
    {
        var result = new List<PngTextChunk>();
        using var fs = File.OpenRead(path);
        using var br = new BinaryReader(fs);

        var sig = br.ReadBytes(8);
        if (!sig.AsSpan().SequenceEqual(Signature)) return result;

        while (fs.Position + 12 <= fs.Length)
        {
            uint length = ReadUInt32BE(br);
            string type = Encoding.ASCII.GetString(br.ReadBytes(4));
            if (length > fs.Length - fs.Position)
            {
                warnings?.Add($"PNG 块 {type} 长度异常，已停止读取。");
                break;
            }

            if (type is "tEXt" or "zTXt" or "iTXt")
            {
                var data = br.ReadBytes((int)length);
                try
                {
                    var chunk = type switch
                    {
                        "tEXt" => ParseText(data),
                        "zTXt" => ParseZText(data),
                        _ => ParseIText(data),
                    };
                    if (chunk is not null) result.Add(chunk);
                }
                catch (Exception ex)
                {
                    warnings?.Add($"无法解析 {type} 块：{ex.Message}");
                }
            }
            else
            {
                fs.Seek(length, SeekOrigin.Current);
            }

            fs.Seek(4, SeekOrigin.Current); // CRC
            if (type == "IEND") break;
        }

        return result;
    }

    private static uint ReadUInt32BE(BinaryReader br)
    {
        var b = br.ReadBytes(4);
        return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
    }

    private static PngTextChunk? ParseText(byte[] data)
    {
        int z = Array.IndexOf(data, (byte)0);
        if (z < 0) return null;
        var key = Encoding.Latin1.GetString(data, 0, z);
        var text = DecodeLatin1OrUtf8(data.AsSpan(z + 1));
        return new PngTextChunk("tEXt", key, text);
    }

    private static PngTextChunk? ParseZText(byte[] data)
    {
        int z = Array.IndexOf(data, (byte)0);
        if (z < 0 || z + 2 > data.Length) return null;
        var key = Encoding.Latin1.GetString(data, 0, z);
        // data[z+1] = 压缩方法（只有 0 = zlib）
        var raw = Inflate(data.AsSpan(z + 2).ToArray());
        return new PngTextChunk("zTXt", key, DecodeLatin1OrUtf8(raw));
    }

    private static PngTextChunk? ParseIText(byte[] data)
    {
        int p = Array.IndexOf(data, (byte)0);
        if (p < 0 || p + 3 > data.Length) return null;
        var key = Encoding.Latin1.GetString(data, 0, p);
        bool compressed = data[p + 1] == 1;
        int pos = p + 3;
        int langEnd = Array.IndexOf(data, (byte)0, pos);
        if (langEnd < 0) return null;
        int transEnd = Array.IndexOf(data, (byte)0, langEnd + 1);
        if (transEnd < 0) return null;
        var payload = data.AsSpan(transEnd + 1).ToArray();
        if (compressed) payload = Inflate(payload);
        return new PngTextChunk("iTXt", key, Encoding.UTF8.GetString(payload));
    }

    private static byte[] Inflate(byte[] zlib)
    {
        using var input = new MemoryStream(zlib);
        using var z = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        z.CopyTo(output);
        return output.ToArray();
    }

    /// <summary>tEXt 规范上是 Latin-1，但很多工具实际写的是 UTF-8，这里优先按 UTF-8 解码。</summary>
    private static string DecodeLatin1OrUtf8(ReadOnlySpan<byte> bytes)
    {
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }
}
