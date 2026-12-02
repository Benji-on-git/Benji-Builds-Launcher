using System;
using System.IO;
using System.Security.Cryptography;

namespace BenjiBuilds.Activators
{
public static class PatchEngine
{
    private const int MaxFileSize = 16 * 1024 * 1024;

    public static string ComputeHash(byte[] data)
    {
        using (SHA256 sha = SHA256.Create())
        {
            return BitConverter.ToString(
                sha.ComputeHash(data)).Replace("-", "");
        }
    }

    public static byte[] ApplyDelta(
        byte[] original,
        byte[] delta)
    {
        using (MemoryStream input = new MemoryStream(delta))
        using (BinaryReader reader = new BinaryReader(input))
        using (MemoryStream output = new MemoryStream())
        {
            byte[] magic = reader.ReadBytes(4);

            if (magic.Length != 4 ||
                magic[0] != 66 ||
                magic[1] != 66 ||
                magic[2] != 68 ||
                magic[3] != 49)
            {
                throw new InvalidDataException(
                    "Invalid BBD1 patch header.");
            }

            int originalLength = reader.ReadInt32();
            int targetLength = reader.ReadInt32();

            if (originalLength != original.Length)
                throw new InvalidDataException(
                    "Original file length mismatch.");

            if (targetLength < 0 ||
                targetLength > MaxFileSize)
                throw new InvalidDataException(
                    "Invalid target file size.");

            bool finished = false;

            while (input.Position < input.Length)
            {
                byte operation = reader.ReadByte();

                if (operation == 255)
                {
                    finished = true;
                    break;
                }

                if (operation == 0)
                {
                    int offset = reader.ReadInt32();
                    int length = reader.ReadInt32();

                    if (offset < 0 ||
                        length <= 0 ||
                        offset > original.Length ||
                        length > original.Length - offset ||
                        length > targetLength - output.Length)
                    {
                        throw new InvalidDataException(
                            "Invalid COPY instruction.");
                    }

                    output.Write(original, offset, length);
                }
                else if (operation == 1)
                {
                    int length = reader.ReadInt32();

                    if (length <= 0 ||
                        length > targetLength - output.Length ||
                        length > input.Length - input.Position)
                    {
                        throw new InvalidDataException(
                            "Invalid INSERT instruction.");
                    }

                    byte[] bytes = reader.ReadBytes(length);

                    if (bytes.Length != length)
                        throw new EndOfStreamException();

                    output.Write(bytes, 0, bytes.Length);
                }
                else
                {
                    throw new InvalidDataException(
                        "Unknown patch instruction.");
                }
            }

            if (!finished ||
                output.Length != targetLength ||
                input.Position != input.Length)
            {
                throw new InvalidDataException(
                    "Incomplete or invalid patch.");
            }

            return output.ToArray();
        }
    }
}

}
