/* The three IL2CPP functions that Doorstop and BepInEx need from GameAssembly.dylib before the game's own code matters. */
#include <stdio.h>
#include <string.h>
static volatile int calls;
int il2cpp_init(const char *domain) { printf("il2cpp_init %s\n", domain); return 1; }
const char *il2cpp_method_get_name(void *method) { return (const char *)method; }
/* Long enough to be hooked, and it must still run after the hook. */
__attribute__((noinline)) void *il2cpp_runtime_invoke(void *method, void *obj, void **params, void **exc) {
  char name[128];
  strncpy(name, (const char *)method, sizeof name - 1); name[sizeof name - 1] = 0;
  calls++;
  printf("invoke %d %s\n", calls, name);
  return method;
}
