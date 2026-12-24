# Uso: python tests/oculto.py "comando do bash > saida.log 2>&1" (la nao ha console: mande a saida para um arquivo)
# Roda o comando numa area de trabalho invisivel do Windows. Tudo o que ele abrir nasce la, sem aparecer nem tirar o foco.
# Enquanto roda, vigia a tela da pessoa: qualquer janela visivel de um processo do teste e contada como falha.
import ctypes as c, ctypes.wintypes as w, sys, time, shutil
u=c.WinDLL("user32",use_last_error=True); k=c.WinDLL("kernel32",use_last_error=True)
class SI(c.Structure): _fields_=[("cb",w.DWORD),("r",w.LPWSTR),("desk",w.LPWSTR),("title",w.LPWSTR)]+[(n,w.DWORD) for n in "x y xs ys xc yc fill flags".split()]+[("show",w.WORD),("r2",w.WORD),("r3",c.c_void_p),("i",w.HANDLE),("o",w.HANDLE),("e",w.HANDLE)]
class PI(c.Structure): _fields_=[("p",w.HANDLE),("t",w.HANDLE),("pid",w.DWORD),("tid",w.DWORD)]
class PE(c.Structure): _fields_=[("size",w.DWORD),("u",w.DWORD),("pid",w.DWORD),("heap",c.c_size_t),("m",w.DWORD),("th",w.DWORD),("parent",w.DWORD),("pri",w.LONG),("fl",w.DWORD),("exe",w.WCHAR*260)]
u.CreateDesktopW.restype=w.HANDLE; u.CreateDesktopW.argtypes=[w.LPCWSTR,c.c_void_p,c.c_void_p,w.DWORD,w.DWORD,c.c_void_p]
k.CreateToolhelp32Snapshot.restype=w.HANDLE; k.Process32FirstW.argtypes=k.Process32NextW.argtypes=[w.HANDLE,c.c_void_p]; k.CloseHandle.argtypes=[w.HANDLE]
k.WaitForSingleObject.argtypes=[w.HANDLE,w.DWORD]; k.GetExitCodeProcess.argtypes=[w.HANDLE,c.c_void_p]; u.GetForegroundWindow.restype=w.HWND
u.GetWindowThreadProcessId.argtypes=[w.HWND,c.c_void_p]; u.IsWindowVisible.argtypes=[w.HWND]
d=u.CreateDesktopW("rbdm-teste",None,None,0,0x10000000,None)
if not d: sys.exit("sem area invisivel: %d"%c.get_last_error())
si=SI(); si.cb=c.sizeof(si); si.desk="WinSta0\\rbdm-teste"; pi=PI()
line=c.create_unicode_buffer('"%s" -c "%s"'%(shutil.which("bash"),sys.argv[1].replace('"','\\"')))
if not k.CreateProcessW(None,line,None,None,False,0x08000000,None,None,c.byref(si),c.byref(pi)): sys.exit("nao abriu: %d"%c.get_last_error())
mine={pi.pid}; seen={}; focus=0; before=None # O que ja estava aberto nunca e do teste: o Windows reaproveita numeros de processo.
def tree():
    s=k.CreateToolhelp32Snapshot(2,0); e=PE(); e.size=c.sizeof(e); rows=[]
    ok=k.Process32FirstW(s,c.byref(e))
    while ok: rows.append((e.pid,e.parent,e.exe)); e.pid in mine and names.__setitem__(e.pid,e.exe); ok=k.Process32NextW(s,c.byref(e))
    k.CloseHandle(s); grew=True
    global before
    if before is None: before={p for p,_,_ in rows if p!=pi.pid}
    alive={p for p,_,_ in rows}; before&=alive
    rows=[x for x in rows if x[0] not in before]
    while grew:
        grew=False
        for p,q,x in rows:
            if q in mine and p not in mine: mine.add(p); names[p]=x; grew=True
names={}
def owner(h): p=w.DWORD(); u.GetWindowThreadProcessId(h,c.byref(p)); return p.value
@c.WINFUNCTYPE(w.BOOL,w.HWND,w.LPARAM)
def look(h,_):
    if u.IsWindowVisible(h) and owner(h) in mine: seen[h]=names.get(owner(h),"?")
    return True
u.EnumDesktopWindows.argtypes=[w.HANDLE,c.c_void_p,w.LPARAM]; there=set()
# Quem tem janela na area invisivel e do teste, mesmo que o processo que o abriu ja tenha saido.
@c.WINFUNCTYPE(w.BOOL,w.HWND,w.LPARAM)
def inside(h,_):
    p=owner(h); mine.add(p)
    if u.IsWindowVisible(h): there.add(p)
    return True
while k.WaitForSingleObject(pi.p,200)==0x102:
    u.EnumDesktopWindows(d,inside,0); tree(); u.EnumWindows(look,0); f=u.GetForegroundWindow()
    if f and owner(f) in mine: focus+=1
code=w.DWORD(); k.GetExitCodeProcess(pi.p,c.byref(code))
print("janelas na sua tela:",len(seen),sorted(set(seen.values())),"| tirou o foco:",focus,"vezes | processos do teste:",len(mine),sorted(set(names.values())),"| com janela na area invisivel:",sorted({names.get(p,"?") for p in there}),"| saida",code.value)
