namespace ICOGenerator.Application.Poc;

public enum CreatePocShareLinkResult
{
    Ok,
    ProjectNotFound,

    /// <summary>Không nhập "Send to" — link không có chủ thì góp ý gửi qua nó không biết là của ai.</summary>
    MissingRecipient,

    /// <summary>Project đã chạm trần số link còn hiệu lực.</summary>
    TooManyLinks
}
