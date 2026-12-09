"""Stage Skia mobile smoke app with the current production runners."""
import pathlib, shutil, sys
root = pathlib.Path(__file__).resolve().parents[3]
out = pathlib.Path(sys.argv[1]).resolve()
out.mkdir(parents=True, exist_ok=True)
shutil.copy2(pathlib.Path(__file__).with_name('App.cs'), out / 'App.cs')
(out / 'SkiaMobile.csproj').write_text(f'''<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><RootNamespace>SkiaMobile</RootNamespace><ApplicationId>org.dotnative.skiamobile</ApplicationId><DotNativeRenderer>skia</DotNativeRenderer><DotNativeRuntime>managed</DotNativeRuntime></PropertyGroup><ItemGroup><ProjectReference Include="{root / 'src/DotNative/DotNative.csproj'}" /></ItemGroup></Project>''')
for platform in ('Android', 'iOS'):
    shutil.copytree(root / 'templates/DotNative.App/Platform' / platform, out / 'Platform' / platform, dirs_exist_ok=True,
                    ignore=shutil.ignore_patterns('bin', 'obj', 'build', '.gradle', 'artifacts'))
print(out)
