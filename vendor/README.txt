River Bots 2 0.5b ships the Harmony / MonoMod / Mono.Cecil assemblies taken
from the official BepInEx 5.4.23.6 win_x64 release (BepInEx\core\), which is
the stack proven on Unity 2019 Mono.

Source zip:
  https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.6/BepInEx_win_x64_5.4.23.6.zip
  SHA256: 6c57a714a892efb4e9e1fef63d608a3391f30ec984031c465404e4ee381a0755

Shipped assemblies (SHA256 of the exact files in this folder):
  0Harmony.dll                  1a21cc03424fc82c3dd1346905d16494536b9595ae4162228d99fb7c285c1031
                                HarmonyX 2.9.0 (AssemblyVersion 2.9.0.0, ProductVersion 2.9.0)
  MonoMod.RuntimeDetour.dll     40e49bb314391cd7bddc2644f8553eeba92c194b940836b103df16955c464e0c
                                MonoMod.RuntimeDetour 22.1.29.1
  MonoMod.Utils.dll             9d1495f147ac93c4f81f84538c1a326e8f8a6aefc78d6289d798f3ce1162c5e9
                                MonoMod.Utils 22.1.29.1
  Mono.Cecil.dll                7ae470288fff4a402899c254d0a76cefef55877f5c54f96e83c797cc5bb6e2f6
  Mono.Cecil.Mdb.dll            5896d1898f616701fff18f3b2c71e6b844d2390ef9f41e1c5fccce8cb27c698e
  Mono.Cecil.Pdb.dll            174db44a067f58561510af746f3caeb032037762c57a31c8d9ee32db25174984
  Mono.Cecil.Rocks.dll          54ac539fb5ddc8b44c0e9acd0fcb7324f89d1a072edf8ebc1b06dd691e3d3927
                                Mono.Cecil 0.10.4.0

These are net20/net35 images (ImageRuntimeVersion v2.0.50727). They do not
reference MonoMod.Core, MonoMod.Backports, MonoMod.Iced, or
System.Runtime.InteropServices.RuntimeInformation. HarmonyX 2.16.1 does, and that stack failed to initialize on this game's Mono.

BepInEx 5.4.23.6 also contains 0Harmony20.dll and HarmonyXInterop.dll; those
are compatibility shims and are not required by River Bots, so they are not
shipped.
