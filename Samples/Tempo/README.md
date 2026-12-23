# Tempo

A weekly running log with five local runs. Select Time to switch the chart and rows to minutes, then Distance to return to kilometres. Resize the desktop window to see the two-column layout at 720 logical pixels.

From the repository root, create a standard DotNative project outside the checkout and replace its starter component.

```sh
dotnet new install DotNative.Templates@0.1.0-rc.7
dotnet new dotnative -n Tempo --bundleId dev.dotnative.tempo -o ../Tempo
cp Samples/Tempo/App.cs ../Tempo/App.cs
cd ../Tempo
```

On Windows use `Copy-Item Samples/Tempo/App.cs ../Tempo/App.cs` in PowerShell for the copy step. Follow the [platform quickstart](https://docs.dotnative.dev/quickstart) to run the app. No service, account or extra plugin is needed.
