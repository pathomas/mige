vcpkg_from_github(
    OUT_SOURCE_PATH SOURCE_PATH
    REPO strukturag/libde265
    REF "v${VERSION}"
    SHA512 fb2207f5a3ba901853f61f345c72130f000134918febbc4f3529c3d289fc79ee7457b3e61660110f698bb4ac15d62426e284034bf870bfbd1859ab3feaa52be8
    HEAD_REF master
    PATCHES
        fix-linkage.patch
        fix-api-visibility.patch
)

# mige overlay addition: upstream v1.1.1's fallback-motion.cc uses
# std::max/std::min without including <algorithm>, which some MSVC/STL
# versions don't pull in transitively (fails with "'max' is not a member of
# 'std'" / C3861). Not present in the upstream vcpkg port as of this
# writing — see https://github.com/strukturag/libde265 for upstream status.
# Done via vcpkg_replace_string (rather than a .patch file) so it isn't
# sensitive to line-offset drift against the exact upstream file.
vcpkg_replace_string(
    "${SOURCE_PATH}/libde265/fallback-motion.cc"
    "#include \"util.h\""
    "#include \"util.h\"\n#include <algorithm>"
)

vcpkg_cmake_configure(
    SOURCE_PATH "${SOURCE_PATH}"
    OPTIONS
        -DENABLE_SDL=OFF
)

vcpkg_cmake_install()
vcpkg_cmake_config_fixup(CONFIG_PATH lib/cmake/libde265)
vcpkg_copy_tools(TOOL_NAMES dec265 AUTO_CLEAN)
vcpkg_fixup_pkgconfig()

if(VCPKG_LIBRARY_LINKAGE STREQUAL "static")
    file(REMOVE_RECURSE "${CURRENT_PACKAGES_DIR}/bin" "${CURRENT_PACKAGES_DIR}/debug/bin")
    vcpkg_replace_string("${CURRENT_PACKAGES_DIR}/include/libde265/de265.h" "defined(LIBDE265_STATIC_BUILD)" "1")
else()
    vcpkg_replace_string("${CURRENT_PACKAGES_DIR}/include/libde265/de265.h" "defined(LIBDE265_STATIC_BUILD)" "0")
endif()

file(REMOVE_RECURSE "${CURRENT_PACKAGES_DIR}/debug/include")
vcpkg_install_copyright(FILE_LIST "${SOURCE_PATH}/COPYING")
