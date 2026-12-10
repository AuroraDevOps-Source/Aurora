set -eu
candidate=/opt/aurora-auth/private/waylanders-article-probe/srp-candidate.json
test ! -e "$candidate"
umask 077
docker exec aurora-auth-api dotnet exec --runtimeconfig /app/Aurora.Api.runtimeconfig.json --depsfile /app/Aurora.Api.deps.json /app/Connection.dll prepare-srp > "$candidate"
docker cp "$candidate" aurora-auth-api:/tmp/waylanders-srp-candidate.json
echo 'Generated protected Waylanders SRP credential.'
