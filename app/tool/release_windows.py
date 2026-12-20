import sys
import subprocess
import os
import re

# Ensure commands run from the Flutter app root
os.chdir(os.path.join(os.path.dirname(__file__), '../'))
root_path = os.getcwd()
print(root_path)

result = subprocess.run('flutter build windows', shell=True, capture_output=True, text=True)
print(result.stdout)
print(result.stderr, file=sys.stderr)
if result.returncode != 0:
    sys.exit(result.returncode)

match = re.search(r"(build\\windows\\(?:x64\\)?runner\\Release)", result.stdout)
if match:
    matched_string = match.group(1)
    print(matched_string)

