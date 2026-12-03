# Compiles a WPF pixel shader (ps_2_0) with Windows' own shader compiler (d3dcompiler_47.dll, part of Windows):
#   powershell -File scripts/compile-shader.ps1 src/Vireo/Assets/goo.fx src/Vireo/Assets/goo.ps
param([Parameter(Mandatory)][string]$Source, [Parameter(Mandatory)][string]$Output)
$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class ShaderCompiler
{
    [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi)]
    private static extern int D3DCompile(byte[] src, UIntPtr size, string name, IntPtr defines, IntPtr include,
        string entry, string target, uint flags1, uint flags2, out IntPtr code, out IntPtr errors);

    private delegate IntPtr GetPointer(IntPtr self);
    private delegate UIntPtr GetSize(IntPtr self);

    private static byte[] Read(IntPtr blob)
    {
        var vtable = Marshal.ReadIntPtr(blob);
        var ptr = Marshal.GetDelegateForFunctionPointer<GetPointer>(Marshal.ReadIntPtr(vtable, 3 * IntPtr.Size))(blob);
        var size = (int)Marshal.GetDelegateForFunctionPointer<GetSize>(Marshal.ReadIntPtr(vtable, 4 * IntPtr.Size))(blob);
        var bytes = new byte[size];
        Marshal.Copy(ptr, bytes, 0, size);
        return bytes;
    }

    public static byte[] Compile(byte[] source)
    {
        IntPtr code, errors;
        var hr = D3DCompile(source, (UIntPtr)source.Length, "shader", IntPtr.Zero, IntPtr.Zero, "main", "ps_2_0", 1u << 15, 0, out code, out errors);
        if (hr < 0) throw new Exception(errors != IntPtr.Zero ? System.Text.Encoding.ASCII.GetString(Read(errors)) : ("D3DCompile failed " + hr));
        return Read(code);
    }
}
'@
$bytes = [ShaderCompiler]::Compile([IO.File]::ReadAllBytes((Resolve-Path $Source)))
[IO.File]::WriteAllBytes((Join-Path (Get-Location) $Output), $bytes)
"$Output ($($bytes.Length) bytes)"
