# The pinned source of everything the build\Get-*.ps1 scripts fetch. Ref is a
# tag or a full commit SHA. LibDe265 is the version of the overlay port in
# build\vcpkg-overlay\libde265: change them together.
# After a change of LibAvif or LibJxl, check the struct offsets and the versions in
# tests\Mige.Tests\Support\ToolReaders.cs: its tests skip with another version.
@{
    Jpegli   = @{ Url = 'https://github.com/google/jpegli.git';         Ref = '031a0077f5799a6041004267fc12b956c1f52a20' }
    LibAvif  = @{ Url = 'https://github.com/AOMediaCodec/libavif.git';  Ref = 'v1.4.2' }
    LibHeif  = @{ Url = 'https://github.com/strukturag/libheif.git';    Ref = 'ee83932b6981b31d7431ba63f2f45b31366dfaa5' }
    LibJxl   = @{ Url = 'https://github.com/libjxl/libjxl.git';         Ref = 'v0.11.2' }
    LibRaw   = @{ Url = 'https://github.com/LibRaw/LibRaw.git';         Ref = 'df226ea4178ccd74245f4f13c23adddfa01411c9' }
    Vcpkg    = @{ Url = 'https://github.com/microsoft/vcpkg.git';       Ref = '04a9d8e5212d01ee1dd9478eadd9caade4f8b0d4' }
    LibDe265 = @{ Url = 'https://github.com/strukturag/libde265.git';   Ref = 'v1.1.1' }
}
