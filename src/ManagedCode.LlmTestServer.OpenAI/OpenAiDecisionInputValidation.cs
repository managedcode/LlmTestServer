using System.Buffers.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace ManagedCode.LlmTestServer.OpenAI;

public static class OpenAiDecisionInputValidation
{
    public const int MaxImages = 128;
    public const int MaxTextLength = 10_485_760;
    public const int MaxImageUrlLength = 1_073_741_824;
    private const string _base64Marker = ";base64,";

    private const int _maxDepth = 32;
    private const int _maxValues = 10_000;
    private const int _maxBytes = 256 * 1024;
    private static readonly JsonSerializerOptions _compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static bool IsValid(JsonElement input)
    {
        var imageCount = 0;
        return IsValid(input, ref imageCount);
    }

    internal static bool IsValid(JsonElement input, ref int imageCount)
    {
        if (input.ValueKind == JsonValueKind.String) { return true; }
        if (input.ValueKind != JsonValueKind.Array) { return false; }
        foreach (var message in input.EnumerateArray())
        {
            if (!ValidMessage(message, ref imageCount)) { return false; }
        }
        return true;
    }

    private static bool ValidMessage(JsonElement message, ref int imageCount)
    {
        if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("role", out var role)
            || role.ValueKind != JsonValueKind.String || role.GetString() != "user"
            || (message.TryGetProperty("type", out var type) && (type.ValueKind != JsonValueKind.String || type.GetString() != "message"))
            || !message.TryGetProperty("content", out var content)) { return false; }
        if (content.ValueKind == JsonValueKind.String) { return true; }
        return ValidParts(content, ref imageCount);
    }

    internal static bool ValidParts(JsonElement content, ref int imageCount)
    {
        if (content.ValueKind != JsonValueKind.Array || content.GetArrayLength() == 0) { return false; }
        foreach (var part in content.EnumerateArray())
        {
            if (!ValidPart(part, ref imageCount)) { return false; }
        }
        return true;
    }

    private static bool ValidPart(JsonElement part, ref int imageCount)
    {
        if (part.ValueKind != JsonValueKind.Object || !part.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String) { return false; }
        if (type.GetString() == "input_text") { return part.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String && text.GetString()!.Length <= MaxTextLength; }
        if (type.GetString() == "input_json") { return part.TryGetProperty("data", out var data) && ValidJson(data); }
        if (type.GetString() != "input_image" || !part.TryGetProperty("image_url", out var imageUrl)
            || imageUrl.ValueKind != JsonValueKind.String || !ValidImageUrl(imageUrl.GetString()!)) { return false; }
        if (part.TryGetProperty("detail", out var detail) && detail.ValueKind != JsonValueKind.Null
            && (detail.ValueKind != JsonValueKind.String || detail.GetString() is not ("low" or "high" or "auto" or "original"))) { return false; }
        return ++imageCount <= MaxImages;
    }

    private static bool ValidJson(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object && (data.ValueKind != JsonValueKind.Array ||
            data.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.Object))) { return false; }
        var values = 0;
        return WithinLimits(data, 0, ref values) && JsonSerializer.SerializeToUtf8Bytes(data, _compact).Length <= _maxBytes;
    }

    private static bool WithinLimits(JsonElement item, int depth, ref int values)
    {
        if (++values > _maxValues) { return false; }
        if (item.ValueKind == JsonValueKind.Object)
        {
            if (depth >= _maxDepth) { return false; }
            foreach (var property in item.EnumerateObject())
            {
                if (!WithinLimits(property.Value, depth + 1, ref values)) { return false; }
            }
        }
        else if (item.ValueKind == JsonValueKind.Array)
        {
            if (depth >= _maxDepth) { return false; }
            foreach (var element in item.EnumerateArray())
            {
                if (!WithinLimits(element, depth + 1, ref values)) { return false; }
            }
        }
        return true;
    }

    private static bool ValidImageUrl(string value)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https") { return true; }
        var marker = value.IndexOf(_base64Marker, StringComparison.Ordinal);
        return value.Length <= MaxImageUrlLength && value.StartsWith("data:", StringComparison.Ordinal) && marker >= "data:".Length
            && Base64.IsValid(value.AsSpan(marker + _base64Marker.Length));
    }
}
