using System.Security.Cryptography;
using System.Text;
using Lens.Core;

namespace Lens.Desktop;

internal sealed class LocalProtection : IProtection
{
    static readonly byte[] Purpose = Encoding.UTF8.GetBytes("lens/desktop/1");
#if LENS_QA
    public const string AppId="LensWidgets-QA";
    public const string NativeName="io.github.lens.widgets_qa";
#else
    public const string AppId = "LensWidgets";
    public const string NativeName = "io.github.lens.widgets";
#endif
    public static string DataPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppId);
    public byte[] Seal(byte[] bytes) => ProtectedData.Protect(bytes, Purpose, DataProtectionScope.CurrentUser);
    public byte[] Open(byte[] bytes) => ProtectedData.Unprotect(bytes, Purpose, DataProtectionScope.CurrentUser);
}
