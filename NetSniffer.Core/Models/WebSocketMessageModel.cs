using System.Text;

namespace NetSniffer.Core.Models;

public class WebSocketMessageModel
{
    public long Id { get; init; }

    public DateTime Time { get; init; } = DateTime.Now;

    // "in" or "out"
    public string Direction { get; init; } = "in";

    public bool IsBinary { get; init; }

    public byte[] Payload { get; init; } = Array.Empty<byte>();

    public int Size => Payload?.Length ?? 0;

    public string? Text
    {
        get
        {
            if (IsBinary || Payload == null || Payload.Length == 0) return null;
            try { return Encoding.UTF8.GetString(Payload); } catch { return null; }
        }
    }

    public string PrettyJson
    {
        get
        {
            var txt = Text;
            if (string.IsNullOrWhiteSpace(txt)) return string.Empty;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(txt);
                return System.Text.Json.JsonSerializer.Serialize(doc, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            }
            catch
            {
                return txt;
            }
        }
    }

    public string Hex
    {
        get
        {
            if (Payload == null || Payload.Length == 0) return string.Empty;
            return BitConverter.ToString(Payload).Replace("-", " ");
        }
    }

    // Optional parsed fields (e.g., channel/event) for quick list view
    public string Channel { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;

    public string Summary
    {
        get
        {
            if (!string.IsNullOrEmpty(EventType)) return EventType;
            if (!string.IsNullOrEmpty(Channel)) return Channel;
            var txt = Text ?? Hex;
            if (string.IsNullOrEmpty(txt)) return string.Empty;
            return txt.Length <= 80 ? txt : txt.Substring(0, 80) + "...";
        }
    }
}
