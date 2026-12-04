"""Inspect a DNA ROM project without changing it."""
from itertools import islice
import os
from pathlib import Path
import re
import subprocess
import sys


def main():
    env = os.environ
    project = Path(env['DNA_PRO'])
    inputs = Path(env.get('DNA_INPUT', project / 'input'))
    decomp = Path(env.get('DNA_DECOMP', project / 'decomp'))
    print('DNA 工程信息检测插件')
    print('当前工程名:', env.get('DNA_PROJECT_NAME', project.name))
    print('工程路径:', project)
    print('--- 镜像文件识别 (input) ---')
    images = sorted(inputs.glob('*.img'))
    if not images:
        print('  (input 目录暂无 .img 文件)')
    for image in images:
        kind = subprocess.check_output([sys.executable, env['DNA_ENGINE'], 'gettype', str(image)], text=True)
        print(f'  {image.name} | 类型: {kind.strip()} | 大小: {image.stat().st_size} B')

    print('--- 已释放权限配置 (decomp/config) ---')
    config = decomp / 'config'
    if config.is_dir():
        for item in sorted(config.iterdir()):
            print(' ', item.name)
    else:
        print('  (暂无 config 目录)')
    if env.get('SHOW_BUILD_PROP', '1') == '1':
        print('--- build.prop 属性检索 ---')
        pattern = re.compile(env.get('FILTER_KEY') or r'ro\.build\.version\.release|ro\.product\.(model|device)|ro\.build\.display\.id')
        for depth in range(4):
            for prop in sorted(decomp.glob('*/' * depth + 'build.prop')):
                print('>>>', prop)
                with prop.open(encoding='utf-8', errors='replace') as source:
                    for line in islice((line for line in source if pattern.search(line)), 30):
                        print(line.rstrip())
    print('检测完成！')


if __name__ == '__main__':
    main()
