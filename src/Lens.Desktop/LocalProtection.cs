using System.Security.Cryptography;
using System.Text;
using Lens.Core;

namespace Lens.Desktop;

internal sealed class LocalProtection : IProtection
{
    static readonly byte[] Purpose=Encoding.UTF8.GetBytes("lens/desktop/1");
    public static string DataPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LensWidgets");
    public byte[] Seal(byte[] bytes)=>ProtectedData.Protect(bytes,Purpose,DataProtectionScope.CurrentUser);
    public byte[] Open(byte[] bytes)=>ProtectedData.Unprotect(bytes,Purpose,DataProtectionScope.CurrentUser);
}
