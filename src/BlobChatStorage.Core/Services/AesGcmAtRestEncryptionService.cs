using System.Buffers.Binary;
using System.Security.Cryptography;

namespace BlobChatStorage.Core.Services;

public class AesGcmAtRestEncryptionService : IAtRestEncryptionService
{
    private readonly byte[] _key;
    public bool IsEnabled { get; }

    private const int DefaultChunkSize = 64 * 1024; // 64KB
    private const int TagSize = 16; // 16 bytes (128-bit) GCM tag
    private static readonly byte[] Magic = System.Text.Encoding.ASCII.GetBytes("BCS1");

    public AesGcmAtRestEncryptionService(byte[] key, bool enabled = false)
    {
        _key = key;
        IsEnabled = enabled && _key.Length >= 32; // 256-bit
    }

    public async Task EncryptToStreamAsync(Stream input, Stream output)
    {
        if (!IsEnabled)
        {
            await input.CopyToAsync(output);
            return;
        }

        using var aes = new AesGcm(_key, TagSize);

        // Header: ["BCS1"(4)][ver(1)=1][tag(1)=16][chunk(4)][length(8)][noncePrefix(8)]
        var header = new byte[4 + 1 + 1 + 4 + 8 + 8];
        Buffer.BlockCopy(Magic, 0, header, 0, 4);
        header[4] = 1; // version
        header[5] = (byte)TagSize;
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(6, 4), (uint)DefaultChunkSize);
        long originalLength = 0;
        if (input.CanSeek)
        {
            try { originalLength = input.Length; } catch { originalLength = 0; }
        }
        // If unknown upfront, we will patch later by rewriting header; for simplicity we buffer length separately
        // We'll compute as we read, then rewrite at the end if stream is seekable. Otherwise write 0.
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(10, 8), originalLength);
        var noncePrefix = RandomNumberGenerator.GetBytes(8);
        Buffer.BlockCopy(noncePrefix, 0, header, 18, 8);
        await output.WriteAsync(header, 0, header.Length);

        var buffer = new byte[DefaultChunkSize];
        var tag = new byte[TagSize];
        int chunkIndex = 0;
        long totalRead = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, 0, buffer.Length)) > 0)
        {
            totalRead += read;
            var plaintext = buffer.AsSpan(0, read).ToArray();
            var ciphertext = new byte[read];
            var nonce = BuildNonce(noncePrefix, chunkIndex);
            aes.Encrypt(nonce, plaintext, ciphertext, tag);
            await output.WriteAsync(ciphertext, 0, ciphertext.Length);
            await output.WriteAsync(tag, 0, tag.Length);
            chunkIndex++;
        }

        // Patch original length into header if possible
        if (output.CanSeek)
        {
            try
            {
                var pos = output.Position; // remember end
                output.Position = 10; // offset of length
                var lenBytes = new byte[8];
                BinaryPrimitives.WriteInt64LittleEndian(lenBytes, totalRead);
                await output.WriteAsync(lenBytes, 0, lenBytes.Length);
                output.Position = pos; // restore
            }
            catch { }
        }
    }

    public async Task<Stream> DecryptToMemoryStreamAsync(Stream encryptedInput)
    {
        if (!IsEnabled)
        {
            var ms = new MemoryStream();
            await encryptedInput.CopyToAsync(ms);
            ms.Position = 0;
            return ms;
        }

        // Peek first 4 bytes to check header vs legacy
        var preamble = new byte[4];
        var readMagic = await ReadExactAsync(encryptedInput, preamble, 0, 4);
        if (!readMagic)
            throw new InvalidOperationException("Encrypted stream too short");

        if (preamble.AsSpan().SequenceEqual(Magic))
        {
            return await DecryptWithHeaderAsync(encryptedInput);
        }
        else
        {
            // Legacy format fallback: preamble were first 4 bytes of nonce, read remaining 8
            var legacyNonce = new byte[12];
            Buffer.BlockCopy(preamble, 0, legacyNonce, 0, 4);
            var rest = new byte[8];
            var ok = await ReadExactAsync(encryptedInput, rest, 0, 8);
            if (!ok) throw new InvalidOperationException("Missing legacy nonce");
            Buffer.BlockCopy(rest, 0, legacyNonce, 4, 8);
            return await DecryptLegacyAsync(encryptedInput, legacyNonce);
        }
    }

    private async Task<Stream> DecryptWithHeaderAsync(Stream input)
    {
        using var aes = new AesGcm(_key, TagSize);

        // We already consumed 4 bytes (magic). Read rest of header
        var headerRest = new byte[1 + 1 + 4 + 8 + 8];
        var ok = await ReadExactAsync(input, headerRest, 0, headerRest.Length);
        if (!ok) throw new InvalidOperationException("Truncated header");

        var version = headerRest[0];
        var tagLen = headerRest[1];
        if (version != 1 || tagLen != TagSize)
            throw new InvalidOperationException("Unsupported encryption format");
        var chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(headerRest.AsSpan(2, 4));
        var originalLength = BinaryPrimitives.ReadInt64LittleEndian(headerRest.AsSpan(6, 8));
        var noncePrefix = headerRest.AsSpan(14, 8).ToArray();

        var output = new MemoryStream(capacity: originalLength > 0 && originalLength < int.MaxValue ? (int)originalLength : 0);

        int chunkIndex = 0;
        long bytesRemaining = originalLength > 0 ? originalLength : long.MaxValue; // if unknown, will read until EOF
        while (bytesRemaining > 0)
        {
            int expectedPlain = (int)Math.Min(chunkSize, bytesRemaining == long.MaxValue ? chunkSize : bytesRemaining);
            // Read ciphertext and tag
            var cipher = new byte[expectedPlain];
            var tag = new byte[TagSize];
            var readCipherOk = await ReadExactAsync(input, cipher, 0, cipher.Length);
            if (!readCipherOk)
            {
                if (originalLength <= 0) break; // unknown length & EOF
                throw new InvalidOperationException("Truncated ciphertext");
            }
            var readTagOk = await ReadExactAsync(input, tag, 0, tag.Length);
            if (!readTagOk) throw new InvalidOperationException("Missing tag");

            var plaintext = new byte[cipher.Length];
            var nonce = BuildNonce(noncePrefix, chunkIndex);
            aes.Decrypt(nonce, cipher, tag, plaintext);
            await output.WriteAsync(plaintext, 0, plaintext.Length);

            if (originalLength > 0)
            {
                bytesRemaining -= plaintext.Length;
            }
            chunkIndex++;
        }

        output.Position = 0;
        return output;
    }

    private async Task<Stream> DecryptLegacyAsync(Stream encryptedRemainder, byte[] nonce)
    {
        using var aes = new AesGcm(_key, TagSize);
        var output = new MemoryStream();
        var buffer = new byte[DefaultChunkSize + TagSize];
        while (true)
        {
            var read = await encryptedRemainder.ReadAsync(buffer, 0, buffer.Length);
            if (read <= 0) break;
            if (read < TagSize) throw new InvalidOperationException("Truncated legacy ciphertext");
            var cipher = buffer.AsSpan(0, read - TagSize).ToArray();
            var tag = buffer.AsSpan(read - TagSize, TagSize).ToArray();
            var plaintext = new byte[cipher.Length];
            aes.Decrypt(nonce, cipher, tag, plaintext);
            await output.WriteAsync(plaintext, 0, plaintext.Length);
        }
        output.Position = 0;
        return output;
    }

    private static byte[] BuildNonce(byte[] prefix8, int chunkIndex)
    {
        var nonce = new byte[12];
        Buffer.BlockCopy(prefix8, 0, nonce, 0, 8);
        BinaryPrimitives.WriteInt32LittleEndian(nonce.AsSpan(8, 4), chunkIndex);
        return nonce;
    }

    private static async Task<bool> ReadExactAsync(Stream s, byte[] buffer, int offset, int count)
    {
        int readTotal = 0;
        while (readTotal < count)
        {
            var r = await s.ReadAsync(buffer, offset + readTotal, count - readTotal);
            if (r <= 0) return false;
            readTotal += r;
        }
        return true;
    }
}


