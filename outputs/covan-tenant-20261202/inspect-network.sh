set -eu
getent ahostsv4 covan.freightopsconnect.com
docker exec aurora-auth-api getent ahostsv4 covan.freightopsconnect.com
python3 /opt/aurora-auth/releases/inspect-covan-network.py
