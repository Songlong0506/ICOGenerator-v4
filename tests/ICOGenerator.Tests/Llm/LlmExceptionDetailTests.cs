using System.Net.Sockets;
using ICOGenerator.Services.Llm;
using Xunit;

namespace ICOGenerator.Tests.Llm;

// Lỗi mạng tới tay người dùng dưới dạng vô dụng nhất có thể: "Retry failed after 4 tries. (An error
// occurred while sending the request.) ×4" — bốn bản sao của cùng một câu CHUNG CHUNG, còn nguyên nhân thật
// (kết nối bị đóng / TLS / DNS) nằm ở InnerException mà không ai in ra. Các test này khóa việc chuỗi nguyên
// nhân phải đi được xuống tới đáy, vì đó là thứ duy nhất phân biệt được các sự cố với nhau.
public class LlmExceptionDetailTests
{
    private static Exception RetryWrapped(Exception cause) =>
        new AggregateException(
            "Retry failed after 4 tries.",
            Enumerable.Range(0, 4).Select(_ => (Exception)new HttpRequestException(
                "An error occurred while sending the request.", cause)));

    [Fact]
    public void Describe_DigsOutTheRealCause_BehindTheRetryWrapper()
    {
        var detail = LlmExceptionDetail.Describe(RetryWrapped(
            new SocketException(10054, "An existing connection was forcibly closed by the remote host")));

        Assert.Contains("Retry failed after 4 tries.", detail);
        Assert.Contains("An error occurred while sending the request.", detail);
        // Điều duy nhất thật sự có ích — và là điều bản cũ đánh rơi.
        Assert.Contains("forcibly closed by the remote host", detail);
        Assert.Contains(nameof(SocketException), detail);
    }

    // Chính sách retry gói BỐN lần thử giống hệt nhau; in cả bốn chỉ làm loãng bong bóng lỗi.
    [Fact]
    public void Describe_DoesNotRepeatTheSameMessageOncePerRetry()
    {
        var detail = LlmExceptionDetail.Describe(RetryWrapped(new IOException("The response ended prematurely.")));

        Assert.Equal(1, detail.Split("An error occurred while sending the request.").Length - 1);
    }

    [Theory]
    [InlineData(typeof(HttpRequestException))]
    [InlineData(typeof(SocketException))]
    [InlineData(typeof(IOException))]
    public void IsTransportFailure_SeesThroughTheRetryWrapper(Type causeType)
    {
        var cause = (Exception)Activator.CreateInstance(causeType)!;
        Assert.True(LlmExceptionDetail.IsTransportFailure(RetryWrapped(cause)));
    }

    // Hỏng khi dựng schema / SDK ném lỗi logic cũng KHÔNG có mã HTTP — nhưng bỏ ảnh gửi lại chẳng cứu được
    // gì, chỉ tốn thêm một round-trip. Phân loại theo họ exception chính là chỗ chặn nhầm lẫn đó.
    [Fact]
    public void IsTransportFailure_IsFalse_ForAnOrdinaryLogicError()
    {
        Assert.False(LlmExceptionDetail.IsTransportFailure(
            new InvalidOperationException("schema generation failed")));
    }

    // "Cắt giữa chừng" phải tách khỏi "không kết nối được": với ca đầu, Test Connection XANH nên câu chỉ
    // đường "đi bấm Test Connection" dắt người dùng vào ngõ cụt.
    [Fact]
    public void IsResponseCutOff_SeesThroughTheRetryWrapper()
    {
        Assert.True(LlmExceptionDetail.IsResponseCutOff(RetryWrapped(
            new HttpIOException(HttpRequestError.ResponseEnded, "The response ended prematurely."))));
    }

    [Fact]
    public void IsResponseCutOff_IsFalse_WhenTheConnectionNeverOpened()
    {
        Assert.False(LlmExceptionDetail.IsResponseCutOff(RetryWrapped(
            new SocketException(10061, "No connection could be made because the target machine actively refused it"))));
    }

    // Gateway trả 403 dạng TRANG WEB: phần đầu là <style> dài, câu lỗi thật nằm sau. Phải bỏ CSS/thẻ để
    // câu đó lên được modal Test Connection thay vì một khung chỉ toàn CSS bị cắt cụt.
    [Fact]
    public void ToReadableText_StripsStyleAndTagsFromHtmlErrorPage()
    {
        var message = "Service request failed.\nStatus: 403 (Forbidden)\n\n" +
            "<!DOCTYPE html><html><head><title>Access Denied</title><style>body { height: 100%; color: #6a6a6a; }</style></head>" +
            "<body><h1>Access Denied</h1><p>Your IP is not allowed &amp; was blocked.</p><script>var x = 1;</script></body></html>";

        var text = LlmExceptionDetail.ToReadableText(message);

        Assert.Contains("Status: 403 (Forbidden)", text);
        Assert.Contains("Access Denied", text);
        Assert.Contains("Your IP is not allowed & was blocked.", text);
        Assert.DoesNotContain("height: 100%", text);
        Assert.DoesNotContain("var x", text);
        Assert.DoesNotContain("<", text);
    }

    [Fact]
    public void ToReadableText_LeavesPlainTextUntouched()
    {
        const string message = "Status: 401 (Unauthorized) {\"error\":{\"message\":\"bad key <x>\"}}";
        Assert.Equal(message, LlmExceptionDetail.ToReadableText(message));
    }
}
