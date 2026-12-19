{ pkgs ? import <nixpkgs> { } }:

pkgs.mkShell {
  packages = [
    pkgs.dotnet-sdk_9
    (pkgs.python3.withPackages (ps: [ ps.pyyaml ]))
  ];

  shellHook = ''
    export DOTNET_CLI_HOME="$PWD/.dotnet"
    export NUGET_PACKAGES="$PWD/.nuget/packages"
  '';
}
