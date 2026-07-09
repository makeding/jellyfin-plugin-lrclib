{ pkgs ? import <nixpkgs> { } }:

pkgs.mkShell {
  packages = [
    pkgs.dotnet-sdk_9
  ];

  shellHook = ''
    export DOTNET_CLI_HOME="$PWD/.dotnet"
    export NUGET_PACKAGES="$PWD/.nuget/packages"
  '';
}
