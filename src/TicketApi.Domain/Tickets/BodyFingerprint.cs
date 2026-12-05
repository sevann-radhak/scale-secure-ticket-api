using System.Buffers.Binary;
using System.Text;

namespace TicketApi.Domain.Tickets;

internal static class BodyFingerprint
{
    public static string Compute(string subject, string description, string? categoryHint)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(description);

        using var buffer = new MemoryStream();
        WriteField(buffer, subject);
        WriteField(buffer, description);
        if (categoryHint is null)
        {
            Span<byte> absent = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(absent, -1);
            buffer.Write(absent);
        }
        else
        {
            WriteField(buffer, categoryHint);
        }

        return Convert.ToHexString(buffer.ToArray());
    }

    private static void WriteField(Stream buffer, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
        buffer.Write(length);
        buffer.Write(bytes);
    }
}
