#define WIN32_LEAN_AND_MEAN
#include <winsock2.h>
#include <windows.h>
#include <winternl.h>
#include <iphlpapi.h>
#include <fwpmu.h>
#include <netioapi.h>
#include <memory>
#include <string>
#pragma comment(lib,"user32.lib")
#pragma comment(lib,"fwpuclnt.lib")
#pragma comment(lib,"iphlpapi.lib")
#pragma comment(lib,"rpcrt4.lib")

static const GUID provider={0x8e0382da,0xc41f,0x461e,{0x8c,0x21,0x7d,0x35,0x45,0x52,0xa9,0xa0}};
static const GUID sublayer={0x519d313b,0x370c,0x47d2,{0xae,0x7c,0xec,0x61,0xcf,0xe3,0x62,0x90}};
static const GUID filters[]={
 {0x091c7089,0x76d7,0x45b2,{0x86,0xb0,0x20,0x48,0xb5,0xa1,0x89,0x01}},
 {0x091c7089,0x76d7,0x45b2,{0x86,0xb0,0x20,0x48,0xb5,0xa1,0x89,0x02}}};
static HANDLE engine=nullptr;
static bool testing=false;

static GUID Key(GUID key){if(testing)key.Data1^=0x80000000;return key;}
struct Blob {FWP_BYTE_BLOB* p=nullptr;~Blob(){if(p)FwpmFreeMemory0((void**)&p);}};
static DWORD Open(bool test) {
 if(engine)return testing==test?ERROR_SUCCESS:ERROR_INVALID_STATE;
 FWPM_SESSION0 session={};session.displayData.name=(wchar_t*)L"Tunnelito kill switch";
 if(test)session.flags=FWPM_SESSION_FLAG_DYNAMIC;
 DWORD error=FwpmEngineOpen0(nullptr,RPC_C_AUTHN_WINNT,nullptr,&session,&engine);
 if(!error)testing=test;return error;
}
static DWORD DeleteFilters() {
 for(const GUID& base:filters){GUID key=Key(base);DWORD error=FwpmFilterDeleteByKey0(engine,&key);if(error&&error!=FWP_E_FILTER_NOT_FOUND)return error;}
 return ERROR_SUCCESS;
}
extern "C" __declspec(dllexport) DWORD __cdecl TunnelitoKillSwitchArm(const wchar_t* core,const wchar_t* tunnel,const wchar_t* testApplication) {
 if(!core||!*core)return ERROR_INVALID_PARAMETER;
 bool test=testApplication&&*testApplication;
 DWORD error=Open(test);if(error)return error;
 Blob app;error=FwpmGetAppIdFromFileName0(test?testApplication:core,&app.p);if(error)return error;
 CharLowerBuffW((wchar_t*)app.p->data,app.p->size/sizeof(wchar_t));
 NET_LUID luid={};
 if(tunnel&&*tunnel){error=ConvertInterfaceAliasToLuid(tunnel,&luid);if(error)return error;}
 error=FwpmTransactionBegin0(engine,0);if(error)return error;
 GUID providerKey=Key(provider),subLayerKey=Key(sublayer);
 FWPM_PROVIDER0 p={};p.providerKey=providerKey;p.displayData.name=(wchar_t*)L"Tunnelito kill switch";if(!test)p.flags=FWPM_PROVIDER_FLAG_PERSISTENT;
 error=FwpmProviderAdd0(engine,&p,nullptr);if(error==FWP_E_ALREADY_EXISTS)error=0;
 if(!error){FWPM_SUBLAYER0 s={};s.subLayerKey=subLayerKey;s.displayData.name=(wchar_t*)L"Tunnelito kill switch";s.providerKey=&providerKey;s.weight=0xffff;if(!test)s.flags=FWPM_SUBLAYER_FLAG_PERSISTENT;error=FwpmSubLayerAdd0(engine,&s,nullptr);if(error==FWP_E_ALREADY_EXISTS)error=0;}
 if(!error)error=DeleteFilters();
 for(int i=0;!error&&i<2;i++){
  FWPM_FILTER_CONDITION0 conditions[3]={};
  conditions[0].fieldKey=FWPM_CONDITION_ALE_APP_ID;conditions[0].matchType=test?FWP_MATCH_EQUAL:FWP_MATCH_NOT_EQUAL;conditions[0].conditionValue.type=FWP_BYTE_BLOB_TYPE;conditions[0].conditionValue.byteBlob=app.p;
  conditions[1].fieldKey=FWPM_CONDITION_IP_LOCAL_INTERFACE;conditions[1].matchType=FWP_MATCH_NOT_EQUAL;conditions[1].conditionValue.type=FWP_UINT64;conditions[1].conditionValue.uint64=&luid.Value;
  conditions[2].fieldKey=FWPM_CONDITION_FLAGS;conditions[2].matchType=FWP_MATCH_FLAGS_NONE_SET;conditions[2].conditionValue.type=FWP_UINT32;conditions[2].conditionValue.uint32=FWP_CONDITION_FLAG_IS_LOOPBACK;
  FWPM_FILTER0 f={};f.filterKey=Key(filters[i]);f.displayData.name=(wchar_t*)L"Tunnelito: block traffic outside VPN";f.providerKey=&providerKey;f.layerKey=i==0?FWPM_LAYER_ALE_AUTH_CONNECT_V4:FWPM_LAYER_ALE_AUTH_CONNECT_V6;f.subLayerKey=subLayerKey;f.action.type=FWP_ACTION_BLOCK;f.weight.type=FWP_UINT8;f.weight.uint8=15;if(luid.Value==0){conditions[1]=conditions[2];f.numFilterConditions=2;}else f.numFilterConditions=3;f.filterCondition=conditions;if(!test)f.flags=FWPM_FILTER_FLAG_PERSISTENT;
  error=FwpmFilterAdd0(engine,&f,nullptr,nullptr);
 }
 if(error){FwpmTransactionAbort0(engine);return error;}
 return FwpmTransactionCommit0(engine);
}
extern "C" __declspec(dllexport) DWORD __cdecl TunnelitoKillSwitchRelease() {
 DWORD error=Open(false);if(error==ERROR_INVALID_STATE&&testing)error=0;if(error)return error;
 error=FwpmTransactionBegin0(engine,0);if(error)return error;
 error=DeleteFilters();if(error){FwpmTransactionAbort0(engine);return error;}
 return FwpmTransactionCommit0(engine);
}
extern "C" __declspec(dllexport) DWORD __cdecl TunnelitoKillSwitchState(DWORD* active) {
 if(!active)return ERROR_INVALID_PARAMETER;*active=0;DWORD error=Open(false);if(error==ERROR_INVALID_STATE&&testing)error=0;if(error)return error;
 for(const GUID& base:filters){GUID key=Key(base);FWPM_FILTER0* f=nullptr;error=FwpmFilterGetByKey0(engine,&key,&f);if(error==FWP_E_FILTER_NOT_FOUND)continue;if(error)return error;if(f->flags&FWPM_FILTER_FLAG_DISABLED){FwpmFreeMemory0((void**)&f);return ERROR_SERVICE_DISABLED;}FwpmFreeMemory0((void**)&f);++*active;}
 return ERROR_SUCCESS;
}
// Test session filters disappear when this process exits, including abnormal exit.
extern "C" __declspec(dllexport) DWORD __cdecl TunnelitoKillSwitchTestUdpDrops(DWORD* count) {
 if(!count||!testing)return ERROR_INVALID_PARAMETER;*count=0;
 HANDLE read=nullptr;DWORD error=FwpmEngineOpen0(nullptr,RPC_C_AUTHN_WINNT,nullptr,nullptr,&read);if(error)return error;
 HANDLE enumeration=nullptr;error=FwpmNetEventCreateEnumHandle0(read,nullptr,&enumeration);
 if(!error){FWPM_NET_EVENT0** events=nullptr;UINT32 entries=0;error=FwpmNetEventEnum0(read,enumeration,10000,&events,&entries);
  if(!error){GUID key=Key(filters[0]);FWPM_FILTER0* filter=nullptr;DWORD found=FwpmFilterGetByKey0(engine,&key,&filter);
   if(!found){for(UINT32 i=0;i<entries;i++)if(events[i]->type==FWPM_NET_EVENT_TYPE_CLASSIFY_DROP&&events[i]->header.ipProtocol==17&&events[i]->classifyDrop->filterId==filter->filterId)++*count;FwpmFreeMemory0((void**)&filter);}}
  if(events)FwpmFreeMemory0((void**)&events);FwpmNetEventDestroyEnumHandle0(read,enumeration);}
 FwpmEngineClose0(read);return error;
}
