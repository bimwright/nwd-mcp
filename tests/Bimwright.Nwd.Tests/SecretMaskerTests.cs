using Bimwright.Nwd.Shared.Security;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Bimwright.Nwd.Tests;

public sealed class SecretMaskerTests
{
    [Theory]
    [InlineData("PRIVATE KEY")]
    [InlineData("RSA PRIVATE KEY")]
    [InlineData("EC PRIVATE KEY")]
    [InlineData("OPENSSH PRIVATE KEY")]
    [InlineData("ENCRYPTED PRIVATE KEY")]
    public void SecretMasker_and_TextRedactor_redact_entire_multiline_pem_private_key_block(string label)
    {
        var input =
            $"prefix\n-----BEGIN {label}-----\n" +
            "MIIEvQIBADANBgkqhkiG9w0BAQEFAASCBKcwggSjAgEAAoIBAQC7synthetic1\n" +
            "SecondBase64BodyLineOfPrivateKeyData+/==\n" +
            $"-----END {label}-----\nsuffix";

        var masked = SecretMasker.Mask(input);
        Assert.Equal("prefix\n***\nsuffix", masked);

        var structured = SecretMasker.MaskStructured(input);
        Assert.Equal("prefix\n[REDACTED]\nsuffix", structured);

        var redacted = TextRedactor.Redact(input);
        Assert.Equal("prefix\n***\nsuffix", redacted);
    }

    [Fact]
    public void Redactors_mask_escaped_json_and_truncated_pem_blocks_and_passwords()
    {
        var jsonPem = JsonConvert.SerializeObject(new
        {
            key = "-----BEGIN RSA PRIVATE KEY-----\nMIIEpAIBAAKCAQEA0Z3VS5synthetic\n-----END RSA PRIVATE KEY-----",
            ok = true
        });
        var redactedJson = TextRedactor.Redact(jsonPem);
        Assert.DoesNotContain("MIIEpAIBAAKCAQEA0Z3VS5synthetic", redactedJson);
        var parsed = JObject.Parse(redactedJson!);
        Assert.Equal("***", parsed.Value<string>("key"));
        Assert.True(parsed.Value<bool>("ok"));

        var truncated =
            "Error reading key:\n-----BEGIN RSA PRIVATE KEY-----\n" +
            "Proc-Type: 4,ENCRYPTED\n" +
            "MIIEpAIBAAKCAQEA0Z3VS5syntheticLine1\n" +
            "SecondSyntheticBase64Line+/==\n" +
            "Next normal diagnostic line";
        var redactedTruncated = TextRedactor.Redact(truncated);
        Assert.DoesNotContain("MIIEpAIBAAKCAQEA0Z3VS5syntheticLine1", redactedTruncated);
        Assert.DoesNotContain("SecondSyntheticBase64Line", redactedTruncated);
        Assert.Contains("Error reading key:\n***\nNext normal diagnostic line", redactedTruncated);

        Assert.Equal("{\\\"password\\\":\\\"***\\\"}", TextRedactor.Redact("{\\\"password\\\":\\\"abc123def456\\\"}"));
        Assert.Equal("password=***", TextRedactor.Redact("password=synthetic-pass-123"));
        Assert.Equal("password: ***", TextRedactor.Redact("password: synthetic-pass-123"));
        Assert.Equal("https://example.test/v1?password=***&format=json",
            TextRedactor.Redact("https://example.test/v1?password=synthetic123&format=json"));
        Assert.Equal("var password = GetPassword();", TextRedactor.Redact("var password = GetPassword();"));
        Assert.Equal("if (password == expected) return;", TextRedactor.Redact("if (password == expected) return;"));
        Assert.Equal("<path>", TextRedactor.Redact("/Users/alice/id_rsa"));
    }
}
