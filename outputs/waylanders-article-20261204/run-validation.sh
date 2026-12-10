set -eu
docker exec aurora-auth-api sh -c 'test ! -e /tmp/waylanders-address-verification && mkdir /tmp/waylanders-address-verification && cp -a /app/. /tmp/waylanders-address-verification/'
docker cp /opt/aurora-auth/private/waylanders-article-probe/Validation.dll aurora-auth-api:/tmp/waylanders-address-verification/Validation.dll
docker cp /opt/aurora-auth/private/waylanders-article-probe/Aurora.Integrations.Nova.fixed.dll aurora-auth-api:/tmp/waylanders-address-verification/Aurora.Integrations.Nova.dll
docker exec aurora-auth-api dotnet exec --runtimeconfig /tmp/waylanders-address-verification/Aurora.Api.runtimeconfig.json --depsfile /tmp/waylanders-address-verification/Aurora.Api.deps.json /tmp/waylanders-address-verification/Validation.dll verify
