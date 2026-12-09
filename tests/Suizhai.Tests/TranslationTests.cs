using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Suizhai.Translation;

namespace Suizhai.Tests;

public class TranslationTests
{
    [Theory]
    [InlineData("https://api.openai.com/v1/", "https://api.openai.com/v1/chat/completions")]
    [InlineData("http://127.0.0.1:11434/v1/chat/completions", "http://127.0.0.1:11434/v1/chat/completions")]
    [InlineData("https://api.example.org/v1/Chat/Completions", "https://api.example.org/v1/Chat/Completions")]
    public void Resolves_compatible_base_and_full_endpoints(string input, string expected) =>
        Assert.Equal(expected, TranslationClient.ResolveEndpoint(input).AbsoluteUri);

    [Fact]
    public async Task Strips_reasoning_think_tags_and_supports_array_message_content()
    {
        var endpoint = TranslationClient.ResolveEndpoint("https://example.org/v1");
        using var thinkClient = new HttpClient(new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"choices":[{"message":{"content":"<think>internal reasoning</think>\n最终译文。"}}]}""",
                Encoding.UTF8, "application/json"),
        })));
        Assert.Equal("最终译文。", await TranslationClient.TranslateAsync(thinkClient, endpoint, "reasoning-model", "",
            "Final text.", "简体中文", CancellationToken.None));

        using var arrayClient = new HttpClient(new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"choices":[{"message":{"content":[{"type":"text","text":"第一句。"},{"type":"text","text":"第二句。"}]}}]}""",
                Encoding.UTF8, "application/json"),
        })));
        Assert.Equal("第一句。第二句。", await TranslationClient.TranslateAsync(arrayClient, endpoint, "array-model", "",
            "Two sentences.", "简体中文", CancellationToken.None));
    }

    [Fact]
    public async Task TestConnectionAsync_measures_latency_and_surfaces_auth_errors()
    {
        var endpoint = TranslationClient.ResolveEndpoint("https://example.org/v1");
        using var okClient = new HttpClient(new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"choices":[{"message":{"content":"你好"}}]}""", Encoding.UTF8, "application/json"),
        })));
        var elapsed = await TranslationClient.TestConnectionAsync(okClient, endpoint, "test-model", "sk-ok", CancellationToken.None);
        Assert.True(elapsed >= TimeSpan.Zero);

        using var authFailClient = new HttpClient(new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized))));
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            TranslationClient.TestConnectionAsync(authFailClient, endpoint, "test-model", "sk-bad", CancellationToken.None));
        Assert.Equal(HttpStatusCode.Unauthorized, ex.StatusCode);
    }

    [Theory]
    [InlineData("http://example.org/v1")]
    [InlineData("https://user:password@example.org/v1")]
    [InlineData("https://example.org/v1?key=ignored")]
    public void Rejects_insecure_or_credential_bearing_addresses(string input) =>
        Assert.Throws<ArgumentException>(() => TranslationClient.ResolveEndpoint(input));

    [Fact]
    public async Task Sends_selected_text_separately_and_extracts_the_translation()
    {
        const string source = "Selected words.\nSecond paragraph.";
        var endpoint = TranslationClient.ResolveEndpoint("https://example.org/v1");
        using var client = new HttpClient(new StubHandler(async (request, token) =>
        {
            Assert.Equal(endpoint, request.RequestUri);
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("stub-key", request.Headers.Authorization!.Parameter);
            using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.Equal("stub-model", payload.RootElement.GetProperty("model").GetString());
            var messages = payload.RootElement.GetProperty("messages");
            Assert.Contains("简体中文", messages[0].GetProperty("content").GetString()!);
            Assert.Equal(source, messages[1].GetProperty("content").GetString());
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"choices":[{"message":{"content":"选中的文字。"}}]}""", Encoding.UTF8, "application/json"),
            };
        }));

        var output = await TranslationClient.TranslateAsync(client, endpoint, "stub-model", "stub-key",
            source, "简体中文", CancellationToken.None);
        Assert.Equal("选中的文字。", output);
    }

    [Fact]
    public async Task Service_response_details_do_not_appear_in_error_text()
    {
        using var client = new HttpClient(new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent("sensitive response details"),
        })));
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            TranslationClient.TranslateAsync(client, TranslationClient.ResolveEndpoint("https://example.org/v1"),
                "stub-model", "stub-key", "Source", "简体中文", CancellationToken.None));
        Assert.Equal(HttpStatusCode.Unauthorized, ex.StatusCode);
        Assert.DoesNotContain("sensitive response details", ex.Message);
    }

    [Fact]
    public async Task Rejects_oversized_response_by_content_length_and_stream()
    {
        var endpoint = TranslationClient.ResolveEndpoint("https://example.org/v1");

        // 1. 声明了超大 Content-Length 时直接拒绝
        using var byHeader = new HttpClient(new StubHandler((_, _) =>
        {
            var payload = new byte[TranslationClient.MaxResponseBytes + 128];
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload),
            });
        }));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            TranslationClient.TranslateAsync(byHeader, endpoint, "stub-model", "stub-key", "Source", "简体中文", CancellationToken.None));

        // 2. 无 Content-Length 的流式响应超过上限时中止读取
        using var byStream = new HttpClient(new StubHandler((_, _) =>
        {
            var oversized = new MemoryStream(new byte[TranslationClient.MaxResponseBytes + 1024]);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new UnsizedStreamContent(oversized),
            });
        }));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            TranslationClient.TranslateAsync(byStream, endpoint, "stub-model", "stub-key", "Source", "简体中文", CancellationToken.None));
    }

    [Fact]
    public async Task Protected_key_is_bound_to_endpoint_and_rejects_tampered_endpoint()
    {
        var original = TranslationClient.ResolveEndpoint("https://api.example.org/v1/");
        var encrypted = TranslationClient.ProtectKey("sk-test-secret-1234", original);
        Assert.NotEmpty(encrypted);
        Assert.DoesNotContain("sk-test-secret-1234", encrypted);

        // 篡改接口地址后无法解密
        var tampered = new Suizhai.Core.Settings.TranslationSettings
        {
            Enabled = true,
            Endpoint = "https://evil.example.net/v1",
            Model = "gpt-4o-mini",
            EncryptedKey = encrypted,
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TranslationClient.TranslateAsync(tampered, "hello", "简体中文", CancellationToken.None));
    }

    sealed class UnsizedStreamContent(Stream stream) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream target, TransportContext? context) => stream.CopyToAsync(target);
        protected override bool TryComputeLength(out long length) { length = -1; return false; }
        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult(stream);
    }

    sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request, cancellationToken);
    }
}
