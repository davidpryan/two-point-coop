/* The IL2CPP functions that Doorstop and BepInEx call in GameAssembly.dylib up to the point where plugins load. */
#include <stdio.h>
#include <string.h>
static volatile int calls;
int il2cpp_init(const char *domain) { printf("il2cpp_init %s\n", domain); return 1; }
const char *il2cpp_method_get_name(void *method) { return (const char *)method; }
/* No domain: Il2CppInterop logs an error and carries on without the game's classes, which this test has none of. */
void *il2cpp_domain_get(void) { return 0; }
void il2cpp_register_log_callback(void *callback) { (void)callback; }
/* Long enough to be hooked, and it must still run after the hook. */
__attribute__((noinline)) void *il2cpp_runtime_invoke(void *method, void *obj, void **params, void **exc) {
  char name[128];
  strncpy(name, (const char *)method, sizeof name - 1); name[sizeof name - 1] = 0;
  calls++;
  printf("invoke %d %s\n", calls, name);
  return method;
}
