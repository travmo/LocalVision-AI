#!/bin/sh
# Copy package-authored license evidence for the reviewed runtime manifest identities.
set -eu
cache=${1:?NuGet cache path required}
manifest=${2:?runtime package manifest required}
out=${3:?absolute output path required}
mkdir -p "$out"
cp "$manifest" "$out/runtime-license-packages.tsv"
tab=$(printf '\t')
while IFS="$tab" read -r package version; do
    [ -n "$package" ] && [ -n "$version" ]
    source="$cache/$package/$version"
    target="$out/$package/$version"
    test -f "$source/$package.nuspec"
    mkdir -p "$target"
    cp "$source/$package.nuspec" "$target/"
    (
        cd "$source"
        find . -type f \( -iname '*license*' -o -iname '*licence*' -o -iname '*notice*' -o -iname '*copyright*' -o -iname '*thirdparty*' -o -iname '*third-party*' \) \
            ! -iname '*.dll' ! -iname '*.so' ! -iname '*.dylib' ! -iname '*.exe' \
            -exec cp --parents '{}' "$target/" \;
    )
done < "$manifest"
