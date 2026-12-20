import os
from pathlib import Path


os.chdir(os.path.join(os.path.dirname(__file__), '../'))
print(os.getcwd())


if __name__ == '__main__':
    change_latest: str = ''
    with open('./docs/changelog.md', 'r', encoding='utf-8') as file:
        log = file.read()
        start_index = log.find('## v')
        if start_index == -1:
            raise SystemExit("docs/changelog.md 中未找到 '## v' 版本标题")
        end_index = log.find('## v', start_index+1)
        change_latest = log[start_index: end_index] if end_index != -1 else log[start_index:]

    print(change_latest)
    with open('CHANGELATEST.md', 'w', encoding='utf-8') as file:
        file.write(change_latest)
    
