namespace ICOGenerator.Application.UserRoles;

/// <summary>Một role của API resource trên IS4 — một hàng của bảng role trên màn User Roles.</summary>
public sealed record IdentityServerRoleVm(Guid Id, string Name);
