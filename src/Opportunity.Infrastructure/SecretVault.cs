using System.Security.Cryptography;
using System.Text;

namespace Opportunity.Infrastructure;

public interface ISecretVault
{
    string? Get(string name);
    void Put(string name, string? value);
}

/// <summary>Segredos protegidos com DPAPI (escopo do usuário Windows). Nunca logados nem devolvidos pela API.</summary>
public sealed class SecretVault : ISecretVault
{
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("central-oportunidades.v1");
    public static readonly string[] AllowedNames = ["openai", "anthropic", "search"];
    readonly Store _store;

    public SecretVault(Store store) => _store = store;

    public string? Get(string name)
    {
        var blob = _store.GetSecretBlob(name);
        if (blob is null) return null;
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Cofre de segredos exige Windows (DPAPI).");
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(blob, Entropy, DataProtectionScope.CurrentUser)); }
        catch (CryptographicException) { return null; } // blob de outro usuário/máquina: tratar como ausente
    }

    public void Put(string name, string? value)
    {
        if (!AllowedNames.Contains(name)) throw new ArgumentException("Nome de segredo inválido.");
        if (string.IsNullOrEmpty(value)) { _store.PutSecret(name, null); return; }
        if (value.Length > 512) throw new ArgumentException("Segredo longo demais.");
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Cofre de segredos exige Windows (DPAPI).");
        _store.PutSecret(name, ProtectedData.Protect(Encoding.UTF8.GetBytes(value.Trim()), Entropy, DataProtectionScope.CurrentUser));
    }
}
