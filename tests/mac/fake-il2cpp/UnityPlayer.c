/* Starts IL2CPP the way Unity's UnityPlayer.dylib does: by name, through dlsym. */
#include <dlfcn.h>
#include <mach-o/dyld.h>
#include <stdio.h>
#include <string.h>
int PlayerMain(void) {
  setvbuf(stdout, 0, _IONBF, 0);   /* so that a crash loses no lines */
  char p[4096]; uint32_t n = sizeof p; _NSGetExecutablePath(p, &n);
  strcpy(strstr(p, "/MacOS/"), "/Frameworks/GameAssembly.dylib");
  void *h = dlopen(p, RTLD_NOW | RTLD_GLOBAL);
  if (!h) { printf("%s\n", dlerror()); return 2; }
  int (*init)(const char *) = dlsym(h, "il2cpp_init");
  void *(*invoke)(void *, void *, void **, void **) = dlsym(h, "il2cpp_runtime_invoke");
  init("IL2CPP Root Domain");
  invoke("Awake", 0, 0, 0);
  invoke("Internal_ActiveSceneChanged", 0, 0, 0);   /* BepInEx loads its plugins at this call */
  void *r = invoke("Update", 0, 0, 0);
  printf("game done %s\n", (char *)r); fflush(stdout);
  return 0;
}
