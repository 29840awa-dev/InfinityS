// InfinityS · short-lived local Windows traffic helper. No service or persistent policy.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#define UNICODE
#define _UNICODE
#define _WIN32_WINNT 0x0A00
#include <winsock2.h>
#include <windows.h>
#include <ws2tcpip.h>
#include <initguid.h>
#include <iphlpapi.h>
#include <fwpmu.h>
#include <evntrace.h>
#include <evntcons.h>
#include <algorithm>
#include <array>
#include <atomic>
#include <cstdint>
#include <map>
#include <mutex>
#include <string>
#include <thread>
#include <vector>
#pragma comment(lib, "fwpuclnt.lib")
#pragma comment(lib, "iphlpapi.lib")
#pragma comment(lib, "advapi32.lib")
#pragma comment(lib, "uuid.lib")

using std::wstring;
namespace {
class Outbound {
    HANDLE engine = nullptr;
public:
    ~Outbound() { clear(); }
    void clear() { if (engine) FwpmEngineClose0(engine); engine = nullptr; }
    static DWORD check(const wstring& app) {
        if (app.size() < 7 || app.size() > 32760 || app[1] != L':' || app[2] != L'\\' ||
            !iswalpha(app[0]) || _wcsicmp(app.c_str()+app.size()-4, L".exe") ||
            app.find_first_of(L"/:*?\"<>|",2) != wstring::npos || app.find(L'\0') != wstring::npos ||
            app.find(L"\\..\\") != wstring::npos || GetDriveTypeW(app.substr(0,3).c_str())!=DRIVE_FIXED) return ERROR_INVALID_NAME;
        wchar_t win[MAX_PATH]{}; GetWindowsDirectoryW(win,MAX_PATH);
        if (!_wcsnicmp(app.c_str(),win,wcslen(win))) return ERROR_ACCESS_DENIED;
        const auto attr=GetFileAttributesW(app.c_str());
        if (attr==INVALID_FILE_ATTRIBUTES || (attr & (FILE_ATTRIBUTE_DIRECTORY|FILE_ATTRIBUTE_REPARSE_POINT))) return ERROR_FILE_NOT_FOUND;
        return ERROR_SUCCESS;
    }
    DWORD block(const std::vector<wstring>& paths) {
        if (paths.empty()) return ERROR_SUCCESS;
        for (auto& path : paths) if (auto e=check(path)) return e;
        if (!engine) {
            FWPM_SESSION0 session{}; session.flags=FWPM_SESSION_FLAG_DYNAMIC;
            session.displayData.name=const_cast<wchar_t*>(L"InfinityS · Hotspot");
            session.txnWaitTimeoutInMSec=3000;
            if (auto e=FwpmEngineOpen0(nullptr,RPC_C_AUTHN_WINNT,nullptr,&session,&engine)) return e;
        }
        // All selected programs and both IP families are committed together or not at all.
        DWORD status=FwpmTransactionBegin0(engine,0); if(status) return status;
        for (auto& path : paths) {
            FWP_BYTE_BLOB* id=nullptr;
            status=FwpmGetAppIdFromFileName0(path.c_str(),&id); if(status) break;
            FWPM_FILTER_CONDITION0 app{}; app.fieldKey=FWPM_CONDITION_ALE_APP_ID; app.matchType=FWP_MATCH_EQUAL;
            app.conditionValue.type=FWP_BYTE_BLOB_TYPE; app.conditionValue.byteBlob=id;
            for (const auto& layer : {FWPM_LAYER_ALE_AUTH_CONNECT_V4, FWPM_LAYER_ALE_AUTH_CONNECT_V6}) {
                FWPM_FILTER0 rule{}; rule.displayData.name=const_cast<wchar_t*>(L"InfinityS · temporary outbound block");
                rule.layerKey=layer; rule.subLayerKey=FWPM_SUBLAYER_UNIVERSAL; rule.action.type=FWP_ACTION_BLOCK;
                rule.numFilterConditions=1; rule.filterCondition=&app;
                status=FwpmFilterAdd0(engine,&rule,nullptr,nullptr); if(status) break;
            }
            FwpmFreeMemory0(reinterpret_cast<void**>(&id)); if(status) break;
        }
        if (!status) status=FwpmTransactionCommit0(engine);
        if (status) FwpmTransactionAbort0(engine);
        return status;
    }
};

// Public Windows Kernel-Network manifest: receive records begin with PID, byte count, local destination.
constexpr GUID netProvider{0x7dd42a49,0x5329,0x4832,{0x8d,0xfd,0x43,0xd9,0x79,0x15,0x3a,0x88}};
constexpr USHORT receiveIds[] = {11,27,43,59};
struct LocalIP { std::array<BYTE,16> bytes{}; unsigned size=0; };
using Counts=std::map<DWORD,ULONGLONG>;
class Receiver {
    struct Config { EVENT_TRACE_PROPERTIES p{}; wchar_t name[96]{}; } config;
    TRACEHANDLE session=0, reader=INVALID_PROCESSTRACE_HANDLE;
    std::thread consumer; std::atomic<bool> ended=false;
    std::vector<LocalIP> local; Counts counts; std::mutex gate;
    static void WINAPI onEvent(EVENT_RECORD* ev) noexcept {
        if (ev->EventHeader.ProviderId != netProvider || ev->EventHeader.EventDescriptor.Version != 0) return;
        auto self=static_cast<Receiver*>(ev->UserContext);
        try { self->accept(ev->EventHeader.EventDescriptor.Id, static_cast<const BYTE*>(ev->UserData),ev->UserDataLength); }
        catch (...) { self->ended=true; }
    }
public:
    ~Receiver(){ stop(); }
    void accept(USHORT type,const BYTE* data,unsigned len) {
        const unsigned n=(type==11 || type==43)?4:(type==27 || type==59)?16:0;
        if (!n || !data || len<8+n) return;
        DWORD pid=0,bytes=0; memcpy(&pid,data,4); memcpy(&bytes,data+4,4);
        if (pid<=4 || !bytes) return;
        // No remote address, port, packet payload or trace file is retained.
        for (const auto& a : local) if (a.size==n && memcmp(data+8,a.bytes.data(),n)==0) {
            std::lock_guard lock(gate); if(counts.size()<8192 || counts.contains(pid)) counts[pid]+=bytes; return;
        }
    }
    void addAddress(const void* ptr,unsigned size){ LocalIP a{}; a.size=size; memcpy(a.bytes.data(),ptr,size); local.push_back(a); }
    Counts take(){ std::lock_guard lock(gate); Counts out; counts.swap(out); return out; }
    bool failed() const { return ended.load(); }
    void stop() {
        if(session) ControlTraceW(session,nullptr,&config.p,EVENT_TRACE_CONTROL_STOP);
        if(reader!=INVALID_PROCESSTRACE_HANDLE) CloseTrace(reader);
        if(consumer.joinable()) consumer.join();
        session=0; reader=INVALID_PROCESSTRACE_HANDLE; ended=false; local.clear(); counts.clear();
    }
    DWORD start(const GUID& adapter,const wstring& tag) {
        NET_LUID luid{}; if (auto e=ConvertInterfaceGuidToLuid(&adapter,&luid)) return e;
        PMIB_UNICASTIPADDRESS_TABLE table=nullptr;
        if(auto e=GetUnicastIpAddressTable(AF_UNSPEC,&table)) return e;
        for(ULONG i=0;i<table->NumEntries;i++) {
            const auto& row=table->Table[i]; if(row.InterfaceLuid.Value!=luid.Value) continue;
            if(row.Address.si_family==AF_INET) addAddress(&row.Address.Ipv4.sin_addr,4);
            if(row.Address.si_family==AF_INET6) addAddress(&row.Address.Ipv6.sin6_addr,16);
        }
        FreeMibTable(table); if (local.empty()) return ERROR_NOT_CONNECTED;
        config={}; wcscpy_s(config.name,(L"InfinityS.Download."+tag).c_str());
        auto& p=config.p; p.Wnode.BufferSize=sizeof(config); p.Wnode.Flags=WNODE_FLAG_TRACED_GUID; p.Wnode.ClientContext=1;
        p.LogFileMode=EVENT_TRACE_REAL_TIME_MODE; p.FlushTimer=1; p.LoggerNameOffset=offsetof(Config,name);
        if(auto e=StartTraceW(&session,config.name,&p)) {session=0; return e;}
        EVENT_TRACE_LOGFILEW log{}; log.LoggerName=config.name; log.Context=this; log.EventRecordCallback=&onEvent;
        log.ProcessTraceMode=PROCESS_TRACE_MODE_EVENT_RECORD|PROCESS_TRACE_MODE_REAL_TIME;
        reader=OpenTraceW(&log); if(reader==INVALID_PROCESSTRACE_HANDLE) return GetLastError();
        struct IdList { BOOLEAN include; UCHAR reserved; USHORT count; USHORT ids[4]; } ids{TRUE,0,4,{}};
        std::copy_n(receiveIds,4,ids.ids);
        EVENT_FILTER_DESCRIPTOR filter{reinterpret_cast<ULONGLONG>(&ids),sizeof(ids),EVENT_FILTER_TYPE_EVENT_ID};
        ENABLE_TRACE_PARAMETERS options{}; options.Version=ENABLE_TRACE_PARAMETERS_VERSION_2;
        options.EnableFilterDesc=&filter; options.FilterDescCount=1;
        if(auto e=EnableTraceEx2(session,&netProvider,EVENT_CONTROL_CODE_ENABLE_PROVIDER,TRACE_LEVEL_VERBOSE,0,0,3000,&options)) return e;
        consumer=std::thread([this]{ auto handle=reader; ProcessTrace(&handle,1,nullptr,nullptr); ended=true; });
        return 0;
    }
};

// The helper accepts only a local, randomly named pipe owned by the sibling client.
// No command runner, persistent rule, service, network socket, or process termination.
struct Channel {
    HANDLE h=INVALID_HANDLE_VALUE;
    ~Channel(){ if(h!=INVALID_HANDLE_VALUE) CloseHandle(h); }
    bool read(void* data,DWORD n) {
        auto dst=static_cast<BYTE*>(data); DWORD got=0;
        while(n){ if(!ReadFile(h,dst,n,&got,nullptr)||!got) return false; n-=got; dst+=got; }
        return true;
    }
    template<class T> bool get(T& value){ return read(&value,sizeof(value)); }
    bool reply(DWORD status, const Counts& counts={}) {
        std::vector<DWORD> words{status,static_cast<DWORD>(counts.size())};
        for (auto [pid,bytes] : counts){words.push_back(pid); words.push_back(static_cast<DWORD>(bytes)); words.push_back(static_cast<DWORD>(bytes>>32));}
        DWORD sent=0, len=static_cast<DWORD>(words.size()*sizeof(DWORD));
        return WriteFile(h,words.data(),len,&sent,nullptr) && sent==len;
    }
    bool connect(const wstring& tag) {
        if(tag.size()!=32 || tag.find_first_not_of(L"0123456789abcdef")!=wstring::npos) return false;
        const wstring name=L"\\\\.\\pipe\\InfinityS.Traffic."+tag;
        h=CreateFileW(name.c_str(),GENERIC_READ | GENERIC_WRITE,0,nullptr,OPEN_EXISTING,SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION,nullptr);
        ULONG pid=0; if(h==INVALID_HANDLE_VALUE || !GetNamedPipeServerProcessId(h,&pid)) return false;
        HANDLE server=OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION,FALSE,pid); if(!server) return false;
        wchar_t host[32768]{},self[32768]{}; DWORD size=32768;
        bool ok=QueryFullProcessImageNameW(server,0,host,&size)!=0; CloseHandle(server);
        if(!ok || !GetModuleFileNameW(nullptr,self,32768)) return false;
        wstring folder(self); folder.resize(folder.find_last_of(L'\\')+1);
#ifdef OFFLINE_CHECKS
        return _wcsicmp((folder+L"InfinityS.Checks.exe").c_str(),host)==0;
#else
        return _wcsicmp((folder+L"v2rayN.exe").c_str(),host)==0;
#endif
    }
};
int serve(const wstring& tag){
    Channel io; if(!io.connect(tag) || !io.reply(0)) return 1;
    Outbound rules; Receiver rx; bool active=false; DWORD op=0;
    while(io.get(op)) {
        if(op==2) { rules.clear(); rx.stop(); active=false; if(!io.reply(0)) break; continue; }
#ifdef OFFLINE_CHECKS
        if(op==3 && active){if(!io.reply(0,{{907,5000000000ULL}})) break; continue;}
#else
        if(op==3 && active){ if(!io.reply(rx.failed()?ERROR_SERVICE_NOT_ACTIVE:0,rx.take())) break; continue; }
#endif
        if(!((op==1 && !active)||(op==4 && active))) break;
        GUID adapter{}; DWORD watch=0, count=0;
        if(op==1 && (!io.get(adapter) || !io.get(watch) || watch>1)) break;
        if(!io.get(count) || count>128 || (op==4 && count!=1)) break;
        std::vector<wstring> paths;
        for(DWORD i=0;i<count;i++){
            DWORD len=0; if(!io.get(len) || !len || len>32760) return 2;
            wstring path(len,L'\0'); if(!io.read(path.data(),len*2)) return 2; paths.push_back(path);
        }
#ifdef OFFLINE_CHECKS
        // This build never opens a filtering or tracing session.
        DWORD status=(count==1 && paths[0]==L"测试.exe") ? 0 : ERROR_INVALID_DATA;
#else
        auto status=rules.block(paths);
        if(!status && watch) status=rx.start(adapter,tag);
#endif
        if(op==1){ active=!status; if(status){rules.clear();rx.stop();} }
        if(!io.reply(status)) break;
    }
    rules.clear(); return 0;
}
}

#ifndef OFFLINE_CHECKS
int WINAPI wWinMain(HINSTANCE,HINSTANCE,PWSTR arg,int){
    SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32);
    try { return serve(arg); } catch(...) {return 3;}
}
#else
#include <cassert>
#include <cstdio>
int wmain(int argc, wchar_t** argv){
    if(argc==2) return serve(argv[1]);
    Receiver rx; BYTE v4[4]={10,0,0,1}; BYTE v6[16]={0x20,1,0x0d,0xb8}; rx.addAddress(v4,4);rx.addAddress(v6,16);
    DWORD sample[8]={900,2048,0}; auto bytes=reinterpret_cast<BYTE*>(sample);
    rx.accept(11,bytes,32); assert(rx.take().empty());
    memcpy(bytes+8,v4,4); rx.accept(10,bytes,32); rx.accept(11,bytes,8); assert(rx.take().empty());
    rx.accept(11,bytes,32); rx.accept(43,bytes,32); sample[0]=901; memcpy(bytes+8,v6,16);
    rx.accept(27,bytes,32); rx.accept(59,bytes,32); auto got=rx.take();
    assert(got.size()==2 && got[900]==4096 && got[901]==4096 && rx.take().empty());
    assert(Outbound::check(L"*.*")!=0 && Outbound::check(L"C:\\Windows\\System32\\cmd.exe")!=0);
    assert(!Channel{}.connect(L"bad/tag"));
    puts("PASS native: synthetic TCP / UDP, IPv4 / IPv6, wrong NIC, event bounds, executable and IPC validation; no WFP or ETW session opened.");
}
#endif
