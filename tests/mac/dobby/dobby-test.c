/* Hooks and unhooks many functions of a library with libdobby.dylib, as BepInEx does, and checks every jump.
     dobby-test <libdobby.dylib> <functions.dylib> */
#include <dlfcn.h>
#include <mach/mach.h>
#include <mach/mach_vm.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>
static int bad;
static void region(const char *what, uint64_t a) {
  mach_vm_address_t s = a; mach_vm_size_t n; vm_region_basic_info_data_64_t i; mach_msg_type_number_t c = VM_REGION_BASIC_INFO_COUNT_64; mach_port_t o;
  int r = mach_vm_region(mach_task_self(), &s, &n, VM_REGION_BASIC_INFO_64, (vm_region_info_t)&i, &c, &o);
  printf("  %s %llx in %llx-%llx kr=%d prot=%d max=%d\n", what, a, s, s + n, r, i.protection, i.max_protection);
}
static void *orig[64]; static uint8_t before[64][16];
/* Every function gets its own argument, so one hook can serve them all. */
static int hook(int x) { return 1000 + ((int (*)(int))orig[x])(x); }
int main(int c, char **v) {
  setvbuf(stdout, 0, _IONBF, 0);
  void *d = dlopen(v[1], RTLD_NOW), *l = dlopen(v[2], RTLD_NOW);
  if (!d || !l) { printf("%s\n", dlerror()); return 2; }
  int (*prepare)(void *, void *, void **) = dlsym(d, "DobbyPrepare"), (*commit)(void *) = dlsym(d, "DobbyCommit"), (*destroy)(void *) = dlsym(d, "DobbyDestroy");
  for (int i = 0; i < 64; i++) {
    char n[8]; snprintf(n, sizeof n, "f%d", i);
    uint8_t *f = dlsym(l, n), was[16]; memcpy(was, f, 16);
    int p = prepare(f, hook, &orig[i]), k = commit(f);
    int32_t disp; memcpy(&disp, f + 2, 4); uint64_t slot = (uint64_t)f + 6 + disp, to = 0; mach_vm_size_t got;
    int r = mach_vm_read_overwrite(mach_task_self(), slot, 8, (mach_vm_address_t)&to, &got);
    if (p || k || r || f[0] != 0xff || to != (uint64_t)hook) {
      bad++; printf("f%d %p prepare=%d commit=%d bytes=%02x%02x disp=%x slot=%llx read=%d holds=%llx want=%p original=%p\n", i, f, p, k, f[0], f[1], disp, slot, r, to, hook, orig[i]);
      region("function", (uint64_t)f); region("slot", slot); region("relocated", (uint64_t)orig[i]); continue;
    }
    memcpy(before[i], was, 16);
  }
  if (bad) return 1;
  for (int i = 0; i < 64; i++) {
    char n[8]; snprintf(n, sizeof n, "f%d", i);
    int (*f)(int) = (int (*)(int))dlsym(l, n), on = f(i); destroy((void *)f); int off = f(i);
    if (on != 1000 + i * 3 || off != i * 3 || memcmp(before[i], (void *)f, 16)) { bad++; printf("f%d hooked=%d unhooked=%d\n", i, on, off); }
  }
  printf("dobby: %d bad\n", bad);
  return bad != 0;
}
