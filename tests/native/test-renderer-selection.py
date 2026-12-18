#!/usr/bin/env python3
"""Exercise actual MSBuild evaluation, CLI diagnostics, and template generation."""
import os
import pathlib
import subprocess
import tempfile
import xml.etree.ElementTree as ET

root = pathlib.Path(__file__).resolve().parents[2]
cli = root / 'tools/DotNative.Cli/bin/Debug/net10.0/DotNative.Cli.dll'


def run(*args, success=True, env=None):
    result = subprocess.run(args, cwd=root, capture_output=True, text=True, env=env)
    output = result.stdout + result.stderr
    if (result.returncode == 0) != success:
        raise AssertionError(output)
    return output


with tempfile.TemporaryDirectory(prefix='dotnative-renderer-') as folder:
    temp = pathlib.Path(folder)
    (temp / 'Renderer.props').write_text('<Project><PropertyGroup><DotNativeRenderer Condition="\'$(Configuration)\' != \'Release\'">skia</DotNativeRenderer></PropertyGroup></Project>')
    project = temp / 'Preview.csproj'
    project.write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><Import Project="Renderer.props" /></Project>')
    args = ['dotnet', str(cli), 'run', 'ios', '--bindings', '--project', str(project), '--runtime', 'invalid']
    result = run(*args, success=False)
    assert 'Renderer: DotNative Skia' in result and 'Runtime must be' in result, result
    result = run(*args, '--renderer', 'native', success=False)
    assert 'Renderer: DotNative Native' in result and 'Runtime must be' in result, result
    result = run(*args, '--renderer', 'typo', success=False)
    assert 'Renderer must be native or skia' in result, result
    # Direct MSBuild/IDE builds cannot accidentally select the native package for Skia.
    guard = temp / 'Guard.proj'
    target = root / 'packaging/DotNative.App/buildTransitive/DotNative.App.targets'
    guard.write_text(f'<Project><Import Project="{target}" /></Project>')
    result = run('dotnet', 'msbuild', str(guard), '-t:ValidateDotNativeRenderer', '-p:DotNativeRenderer=skia', success=False)
    assert 'DNRENDER002' in result, result
    run('dotnet', 'msbuild', str(guard), '-t:ValidateDotNativeRenderer', '-p:DotNativeRenderer=native')
    hive = str(temp / 'hive')
    run('dotnet', 'new', 'install', str(root / 'templates/DotNative.App'), '--debug:custom-hive', hive)
    for renderer in ('native', 'skia'):
        output = temp / renderer
        run('dotnet', 'new', 'dotnative', '-n', 'TestApp', '-o', str(output), '--renderer', renderer, '--debug:custom-hive', hive)
        tree = ET.parse(output / 'TestApp.csproj')
        assert tree.find('.//DotNativeRenderer').text == renderer
    run('dotnet', 'new', 'dotnative', '-n', 'Invalid', '-o', str(temp / 'bad'), '--renderer', 'typo', '--debug:custom-hive', hive, success=False)
    run('dotnet', 'run', '--project', str(root / 'tests/DotNative.Template.Tests'), env={**os.environ, 'DOTNATIVE_TEMPLATE_HIVE': hive})
print('PASS imported renderer setting, CLI override, invalid value, direct-build guard and both template choices')
