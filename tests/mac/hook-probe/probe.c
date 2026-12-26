/* Which way of patching code takes effect in this process? Built for x86_64 and run under Rosetta in CI. */
#include <dlfcn.h>
#include <mach/mach.h>
#include <mach/mach_vm.h>
#include <libkern/OSCacheControl.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>
#include <sys/mman.h>
#include <unistd.h>
static int hooked(void) { return 2; }
static int by_remap(uint8_t *at, const uint8_t *b, size_t n) {   /* what Dobby does */
  size_t pg = sysconf(_SC_PAGESIZE); uint8_t *p = (uint8_t *)((uintptr_t)at & ~(pg - 1));
  uint8_t *m = mmap(0, pg, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
  memcpy(m, p, pg); memcpy(m + (at - p), b, n); mprotect(m, pg, PROT_READ | PROT_EXEC);
  mach_vm_address_t d = (mach_vm_address_t)p; vm_prot_t c, x;
  int r = mach_vm_remap(mach_task_self(), &d, pg, 0, VM_FLAGS_OVERWRITE | VM_FLAGS_FIXED, mach_task_self(), (mach_vm_address_t)m, TRUE, &c, &x, VM_INHERIT_COPY);
  munmap(m, pg); return r;
}
static int by_protect(uint8_t *at, const uint8_t *b, size_t n, vm_prot_t during) {
  size_t pg = sysconf(_SC_PAGESIZE); uintptr_t p = (uintptr_t)at & ~(pg - 1), e = ((uintptr_t)at + n + pg - 1) & ~(pg - 1);
  int r = mach_vm_protect(mach_task_self(), p, e - p, FALSE, during | VM_PROT_COPY); if (r) return r;
  memcpy(at, b, n);
  return mach_vm_protect(mach_task_self(), p, e - p, FALSE, VM_PROT_READ | VM_PROT_EXECUTE);
}
int main(int c, char **v) {
  setvbuf(stdout, 0, _IONBF, 0);
  int how = v[1][0] - '0', warm = v[2][0] - '0';
  int (*f)(void) = dlsym(dlopen(v[3], RTLD_NOW), "target");
  int before = warm ? f() : 1;
  uint8_t jmp[14] = {0xff, 0x25, 0, 0, 0, 0}, old[14]; void *t = hooked; memcpy(jmp + 6, &t, 8); memcpy(old, f, 14);
  int r = how == 0 ? by_remap((uint8_t *)f, jmp, 14) : by_protect((uint8_t *)f, jmp, 14, VM_PROT_READ | VM_PROT_WRITE | (how == 2 ? VM_PROT_EXECUTE : 0));
  sys_icache_invalidate(f, 14);
  int same = !memcmp(f, jmp, 14), on = f();
  int r2 = how == 0 ? by_remap((uint8_t *)f, old, 14) : by_protect((uint8_t *)f, old, 14, VM_PROT_READ | VM_PROT_WRITE | (how == 2 ? VM_PROT_EXECUTE : 0));
  sys_icache_invalidate(f, 14);
  printf("how=%s warm=%d page=%ld kr=%d,%d bytes=%d before=%d hooked=%d restored=%d\n", (char *[]){"remap", "rw-copy", "rwx-copy"}[how], warm, sysconf(_SC_PAGESIZE), r, r2, same, before, on, f());
  return on != 2;
}
