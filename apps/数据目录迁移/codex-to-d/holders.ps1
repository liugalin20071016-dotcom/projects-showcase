# 找出哪些程序正占着某个文件夹（含里面的文件、工作目录）。由 switch.ps1 调用。
Add-Type -TypeDefinition @'
using System;using System.Collections.Generic;using System.Runtime.InteropServices;using System.Text;using System.Threading;
public class HF{
[DllImport("ntdll")]static extern int NtQuerySystemInformation(int c,IntPtr b,int l,out int r);
[DllImport("kernel32")]static extern IntPtr OpenProcess(int a,bool i,int p);
[DllImport("kernel32")]static extern bool DuplicateHandle(IntPtr sp,IntPtr h,IntPtr tp,out IntPtr o,int a,bool i,int opt);
[DllImport("kernel32")]static extern IntPtr GetCurrentProcess();
[DllImport("kernel32")]static extern bool CloseHandle(IntPtr h);
[DllImport("kernel32")]static extern int GetFileType(IntPtr h);
[DllImport("kernel32",CharSet=CharSet.Unicode)]static extern int GetFinalPathNameByHandle(IntPtr h,StringBuilder s,int n,int f);
static IntPtr Snap(){int len=1<<24,r;while(true){IntPtr b=Marshal.AllocHGlobal(len);int st=NtQuerySystemInformation(64,b,len,out r);if(st!=unchecked((int)0xC0000004))return b;Marshal.FreeHGlobal(b);len*=2;}}
public static int TypeOf(IntPtr h,int me){IntPtr b=Snap();long n=Marshal.ReadInt64(b);for(long i=0;i<n;i++){IntPtr e=new IntPtr(b.ToInt64()+16+i*40);if(Marshal.ReadInt64(e,8)==me&&Marshal.ReadInt64(e,16)==h.ToInt64())return (ushort)Marshal.ReadInt16(e,30);}return -1;}
public static string[] Run(string root,int fileType,int skip){
 var res=new HashSet<string>();var procs=new Dictionary<int,IntPtr>();IntPtr b=Snap();long n=Marshal.ReadInt64(b);string a=@"\\?\"+root;
 for(long i=0;i<n;i++){IntPtr e=new IntPtr(b.ToInt64()+16+i*40);int pid=(int)Marshal.ReadInt64(e,8);if(pid==skip||pid==4)continue;
  if((ushort)Marshal.ReadInt16(e,30)!=fileType)continue;IntPtr ph;
  if(!procs.TryGetValue(pid,out ph)){ph=OpenProcess(0x40,false,pid);procs[pid]=ph;}
  if(ph==IntPtr.Zero)continue;IntPtr d;if(!DuplicateHandle(ph,new IntPtr(Marshal.ReadInt64(e,16)),GetCurrentProcess(),out d,0,false,2))continue;
  string got=null;var t=new Thread(()=>{try{if(GetFileType(d)==1){var s=new StringBuilder(2048);if(GetFinalPathNameByHandle(d,s,2048,0)>0)got=s.ToString();}}catch{}});t.IsBackground=true;t.Start();
  if(t.Join(100)){CloseHandle(d);if(got!=null&&(got.Equals(a,StringComparison.OrdinalIgnoreCase)||got.StartsWith(a+@"\",StringComparison.OrdinalIgnoreCase)))res.Add(pid+"|"+got.Substring(4));}
 }
 foreach(IntPtr p in procs.Values)if(p!=IntPtr.Zero)CloseHandle(p);
 var o=new string[res.Count];res.CopyTo(o);return o;}
}
'@
function Get-Holders($root){   # 返回 进程号、名字、命令行、占着的路径
  $fs=New-Object IO.FileStream "$env:windir\win.ini",'Open','Read','ReadWrite'
  try { $ty=[HF]::TypeOf($fs.SafeFileHandle.DangerousGetHandle(),$PID) } finally { $fs.Dispose() }
  [HF]::Run($root,$ty,$PID) | Group-Object { ($_ -split '\|',2)[0] } | ForEach-Object {
    $id=[int]$_.Name; $w=Get-CimInstance Win32_Process -Filter "ProcessId=$id"
    [pscustomobject]@{ Id=$id; Name=$w.Name; Started=$w.CreationDate; Cmd=$w.CommandLine; Path=($_.Group[0] -split '\|',2)[1] } } }
