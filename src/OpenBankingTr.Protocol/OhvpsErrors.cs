namespace OpenBankingTr.Protocol;

public sealed record FieldError(string? ObjectName, string Field, string MessageTr, string Message, string Code)
{
    public static FieldError Missing(string field, string? objectName = null) =>
        new(objectName, field, "boş değer olamaz", "must not be null", "TR.OHVPS.Field.Missing");

    public static FieldError Invalid(string field, string messageTr, string message, string? objectName = null) =>
        new(objectName, field, messageTr, message, "TR.OHVPS.Field.Invalid");
}

/// <summary>Bölüm 3.18'deki hata nesnesi.</summary>
public sealed record OhvpsErrorBody
{
    public required string Path { get; init; }
    public required string Id { get; init; }
    public required DateTimeOffset Timestamp { get; init; }
    public required int HttpCode { get; init; }
    public required string HttpMessage { get; init; }
    public required string MoreInformation { get; init; }
    public required string MoreInformationTr { get; init; }
    public required string ErrorCode { get; init; }
    public IReadOnlyList<FieldError>? FieldErrors { get; init; }
}

public sealed record OhvpsError(int HttpCode, string Code, string MessageTr, string Message)
{
    // Standart, her hata kodu için HTTP durumunu tek tek vermez. Boş bırakılan yerlerde
    // bölüm 3.18'deki 400/401/403/404 tanımlarına en yakın durum seçildi.
    public static readonly OhvpsError InvalidFormat = new(400, "TR.OHVPS.Resource.InvalidFormat", "Şema kontrolleri başarısız", "Validation error");
    public static readonly OhvpsError MissingSignature = new(400, "TR.OHVPS.Resource.MissingSignature", "X-JWS-Signature başlığı eksik", "Signature is missing");
    public static readonly OhvpsError InvalidSignature = new(400, "TR.OHVPS.Resource.InvalidSignature", "Mesaj imzası doğrulanamadı", "Signature could not be verified");
    public static readonly OhvpsError ConsentMismatch = new(400, "TR.OHVPS.Resource.ConsentMismatch", "Rıza durumu bu işleme uygun değil", "Consent status does not allow this operation");
    public static readonly OhvpsError ConsentRevoked = new(403, "TR.OHVPS.Resource.ConsentRevoked", "Rıza iptal edilmiş veya sonlanmış", "Consent is cancelled or terminated");
    public static readonly OhvpsError NotFound = new(404, "TR.OHVPS.Resource.NotFound", "Kaynak bulunamadı", "Resource not found");
    public static readonly OhvpsError MethodNotAllowed = new(405, "TR.OHVPS.Resource.MethodNotAllowed", "İstek yapılan URL için izin verilmeyen metot", "Method not allowed");
    public static readonly OhvpsError UnsupportedMediaType = new(415, "TR.OHVPS.Resource.UnsupportedMediaType", "Desteklenmeyen içerik tipi", "Content type not supported");

    public static readonly OhvpsError InvalidToken = new(401, "TR.OHVPS.Connection.InvalidToken", "Belirteç geçersiz veya süresi dolmuş", "Token is invalid or expired");
    public static readonly OhvpsError InvalidAspsp = new(400, "TR.OHVPS.Connection.InvalidASPSP", "Geçersiz HHS kodu", "Invalid ASPSP Code");
    public static readonly OhvpsError InvalidTpp = new(400, "TR.OHVPS.Connection.InvalidTPP", "Geçersiz YÖS kodu", "Invalid TPP Code");
    public static readonly OhvpsError InvalidTppRole = new(403, "TR.OHVPS.Connection.InvalidTPPRole", "YÖS'ün bu servis için yetkisi yok", "Invalid TPP Role");
    public static readonly OhvpsError ExceededRate = new(429, "TR.OHVPS.Connection.ExceededRate", "Erişim sıklığı limiti aşımı", "Exceeded rate");

    public static readonly OhvpsError RedirectMismatch = new(400, "TR.OHVPS.Business.TPPRedirectionAddressMismatch", "Yönlendirme adresi YÖS kaydıyla uyuşmuyor", "Redirect address does not match the TPP record");
    public static readonly OhvpsError CustomerNotFound = new(400, "TR.OHVPS.Business.CustomerNotFound", "Müşteri bulunamadı", "Customer not found");
    public static readonly OhvpsError BusinessCustomerMismatch = new(400, "TR.OHVPS.Business.BusinessCustomerMismatch", "Kurum kimliği bireysel bir müşteriye ait", "Institution identity belongs to an individual customer");
    public static readonly OhvpsError ConsentAlreadyExists = new(400, "TR.OHVPS.Business.ConsentAlreadyExists", "Müşterinin aktif bir rızası var", "An active consent already exists");
    public static readonly OhvpsError ConsentStatusNotForUpdate = new(400, "TR.OHVPS.Business.ConsentStatusNotforUpdate", "Önceki rızanın durumu güncellemeye uygun değil", "Previous consent status is not suitable for update");
    public static readonly OhvpsError IncorrectPermissionType = new(400, "TR.OHVPS.Business.IncorrectPermissionType", "İzin türleri birlikte kullanılamaz", "Permission type combination is not allowed");
    public static readonly OhvpsError PermissionTypeNotSupported = new(400, "TR.OHVPS.Business.PermissionTypeNotSupported", "İzin türü desteklenmiyor", "Permission type is not supported");
    public static readonly OhvpsError PermissionNotGranted = PermissionTypeNotSupported with { HttpCode = 403, MessageTr = "ÖHK bu bilgi için izin vermemiş", Message = "Permission is not granted by the customer" };
    public static readonly OhvpsError EventSubscriptionNotFound = new(400, "TR.OHVPS.Business.EventSubscriptionNotFound", "KAYNAK_GUNCELLENDI olay aboneliği bulunamadı", "Event subscription not found");
    public static readonly OhvpsError DecoupledNotSupported = new(400, "TR.OHVPS.Business.DecoupledAuthenticationNotSupported", "Ayrık GKD desteklenmiyor", "Decoupled authentication is not supported");
    public static readonly OhvpsError InvalidStartEndTime = new(400, "TR.OHVPS.Business.InvalidStartEndTime", "Sorgu tarih aralığı geçersiz", "Query date range is not allowed");

    public static readonly OhvpsError InternalError = new(500, "TR.OHVPS.Server.InternalError", "Beklenmeyen bir durumla karşılaşıldı", "Unexpected condition was encountered");
}

public sealed class OhvpsException(OhvpsError error, IReadOnlyList<FieldError>? fieldErrors = null)
    : Exception(error.Code)
{
    public OhvpsError Error { get; } = error;

    public IReadOnlyList<FieldError>? FieldErrors { get; } = fieldErrors;

    /// <summary>Yalnız 429 yanıtlarında: yeniden denemeden önce beklenecek saniye.</summary>
    public long? RetryAfterSeconds { get; init; }

    public static OhvpsException InvalidField(string field, string messageTr, string message) =>
        new(OhvpsError.InvalidFormat, [FieldError.Invalid(field, messageTr, message)]);
}
