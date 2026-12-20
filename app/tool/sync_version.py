import ruamel.yaml
import argparse
import re
import pathlib

# pip install ruamel.yaml 

def sync_version(new_version: str = None):
    """
    输入不带 v 三个数字的版本号，例如 1.0.0
    """

    file_name = pathlib.Path(__file__).resolve().parents[1] / 'pubspec.yaml'
    with open(file_name, 'r', encoding='utf-8') as file:
        yaml = ruamel.yaml.YAML()
        yaml.preserve_quotes = True
        pubspec = yaml.load(file)
        if 'version' not in pubspec:
            raise ValueError("Missing 'version' in pubspec.yaml")
        current_version = pubspec['version']
        match = re.match(r'(.+?)\+(.+)', current_version)  
        if match:
            current_version = match.group(1)
            if not match.group(2).isdigit():
                raise ValueError(
                    f"Build number is not numeric in version: {pubspec['version']}"
                )
            current_build_number = int(match.group(2))
        else:
            raise ValueError(f"Invalid version format: {current_version}")
        
        # 
        if new_version is not None:
            if re.fullmatch(r'\d+\.\d+\.\d+', new_version) is None:
                raise ValueError("Expected new version in x.y.z format")
            write_version: str = f"{new_version}+{current_build_number + 1}"
            msix_version: str = f'{new_version}.0'
        else:
            write_version: str = f'{current_version}+{current_build_number + 1}'
            msix_version: str = f'{current_version}.0'

        # 写入到 msix 的版本号
        pubspec['msix_config'] = pubspec.get('msix_config') or {}
        pubspec['msix_config']['msix_version'] = msix_version
        pubspec['version'] = write_version

    with open(file_name, 'w', encoding='utf-8') as file:
        yaml.dump(pubspec, file)



if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument(
        "--newversion",
        type=str,
        default=None,
        help="New version to sync. Default to version in CHANGELOG.md",
    )
    args, _ = parser.parse_known_args()
    sync_version(args.newversion)
