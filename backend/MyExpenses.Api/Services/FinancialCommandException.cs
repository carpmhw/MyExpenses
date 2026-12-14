namespace MyExpenses.Api.Services;

/// <summary>Represents an expected financial command failure that can be mapped to HTTP ProblemDetails.</summary>
public sealed class FinancialCommandException : Exception
{
    /// <summary>建立帶有預期 HTTP 狀態碼與機器可讀錯誤碼的命令失敗。</summary>
    public FinancialCommandException(
        int statusCode,
        string title,
        string detail,
        string? code = null,
        IReadOnlyDictionary<string, object?>? extensions = null)
        : base(detail)
    {
        StatusCode = statusCode;
        Title = title;
        Detail = detail;
        Code = code;
        Extensions = extensions;
    }

    public int StatusCode { get; }
    public string Title { get; }
    public string Detail { get; }
    public string? Code { get; }
    /// <summary>需要呈現給使用者核對的最新狀態（例如餘額、合計與差額），不含敏感資料。</summary>
    public IReadOnlyDictionary<string, object?>? Extensions { get; }

    /// <summary>將命令失敗轉成含 code 與核對資料的 ProblemDetails 回應。</summary>
    public IResult ToProblem()
    {
        var extensions = new Dictionary<string, object?>();
        if (Code is not null)
            extensions["code"] = Code;
        if (Extensions is not null)
            foreach (var (key, value) in Extensions)
                extensions[key] = value;
        return Results.Problem(
            statusCode: StatusCode,
            title: Title,
            detail: Detail,
            extensions: extensions.Count == 0 ? null : extensions);
    }
}
