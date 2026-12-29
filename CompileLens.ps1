$ErrorActionPreference='Stop'
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using System.IO;
public class ShaderCompiler {
 [DllImport("d3dcompiler_47.dll",CallingConvention=CallingConvention.StdCall)]
 static extern int D3DCompile(byte[] source,UIntPtr size,string name,IntPtr defines,IntPtr include,string entry,string target,uint flags,uint extra,out IntPtr code,out IntPtr errors);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)]delegate IntPtr Method(IntPtr blob);
 static byte[] Bytes(IntPtr ptr) {
  IntPtr Get(int slot) => Marshal.GetDelegateForFunctionPointer<Method>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(ptr),slot*IntPtr.Size))(ptr);
  var output=new byte[(int)Get(4)]; Marshal.Copy(Get(3),output,0,output.Length); return output;
 }
 public static void Compile(string name) {
  var data=File.ReadAllBytes(name+".hlsl"); IntPtr code,errors;
  int hr=D3DCompile(data,(UIntPtr)data.Length,name,IntPtr.Zero,IntPtr.Zero,"main","ps_2_0",1<<15,0,out code,out errors);
  if(errors!=IntPtr.Zero) { Console.WriteLine(System.Text.Encoding.ASCII.GetString(Bytes(errors))); Marshal.Release(errors); }
  Marshal.ThrowExceptionForHR(hr);
  File.WriteAllBytes(name+".ps",Bytes(code)); Marshal.Release(code);
 }
}
"@
[ShaderCompiler]::Compile((Join-Path $PSScriptRoot 'Lens'))
