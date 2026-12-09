using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Server;

/// <summary>
/// JToken.Parse that keeps ISO date strings as strings. Newtonsoft's default reads them as DateTime, so a result
/// read and written again came back changed ("+00:00" in local time, trailing zeros dropped). Use it wherever a
/// tool result is parsed to be written back.
/// </summary>
internal static class RawJson
{
    public static JToken Parse(string text)
    {
        using var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None };
        var token = JToken.ReadFrom(reader);
        // Same rule as JToken.Parse: nothing but comments may follow the value.
        while (reader.Read())
        {
            if (reader.TokenType != JsonToken.Comment)
                throw new JsonReaderException("Additional text found in JSON string after finishing deserializing object.");
        }
        return token;
    }
}
