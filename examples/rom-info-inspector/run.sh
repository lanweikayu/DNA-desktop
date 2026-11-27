#!/usr/bin/env bash
set -euo pipefail

echo "=========================================="
echo "  DNA 工程信息检测插件 (v1.0.0)"
echo "=========================================="
echo "当前工程名: ${DNA_PROJECT_NAME:-unknown}"
echo "工程路径:   ${DNA_PRO:-unknown}"
echo "总工程目录: ${DNA_DIR:-unknown}"
echo "工具链目录: ${DNA_TOOLS_DIR:-unknown}"
echo ""

echo "--- 镜像文件识别 (input) ---"
shopt -s nullglob
found_img=0
for img in "${DNA_INPUT:-${DNA_PRO}/input}"/*.img; do
  found_img=1
  itype=$(python3 -u "${DNA_ENGINE}" gettype "${img}")
  fsize=$(du -h "${img}" | cut -f1)
  echo "  $(basename "${img}")  |  类型: ${itype}  |  大小: ${fsize}"
done
if [[ "${found_img}" -eq 0 ]]; then
  echo "  (input 目录暂无 .img 文件)"
fi

echo ""
echo "--- 已释放权限配置 (decomp/config) ---"
if [[ -d "${DNA_DECOMP:-${DNA_PRO}/decomp}/config" ]]; then
  ls -lh "${DNA_DECOMP:-${DNA_PRO}/decomp}/config"
else
  echo "  (暂无 config 目录)"
fi

if [[ "${SHOW_BUILD_PROP:-1}" == "1" ]]; then
  echo ""
  echo "--- build.prop 属性检索 ---"
  pattern="${FILTER_KEY:-ro\.build\.version\.release|ro\.product\.model|ro\.product\.device|ro\.build\.display\.id}"
  while IFS= read -r propfile; do
    echo ">>> ${propfile}"
    grep -E "${pattern}" "${propfile}" | head -n 30 || true
  done < <(find "${DNA_DECOMP:-${DNA_PRO}/decomp}" -maxdepth 4 -name "build.prop" 2>/dev/null || true)
fi

echo ""
echo "检测完成！"
