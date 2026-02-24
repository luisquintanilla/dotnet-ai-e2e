#!/usr/bin/env bash
set -e

echo "=== Installing Aspire CLI ==="
dotnet tool install --global aspire.cli --prerelease
export PATH="$HOME/.dotnet/tools:$PATH"

echo "=== Restoring .NET packages ==="
cd ContosoSupport
dotnet restore

echo "=== Syncing Python dependencies ==="
cd PythonSentiment
uv sync
cd ..

echo ""
echo "============================================"
echo "  Setup complete!"
echo ""
echo "  Next steps:"
echo "    1. Set your Azure OpenAI connection string:"
echo "       cd ContosoSupport/ContosoSupport.AppHost"
echo "       dotnet user-secrets set \"ConnectionStrings:openai\" \"https://{your-account}.openai.azure.com/\""
echo ""
echo "    2. Log in to Azure (for DefaultAzureCredential):"
echo "       az login"
echo ""
echo "    3. Run the app:"
echo "       aspire run"
echo "       # or: dotnet run --project ContosoSupport/ContosoSupport.AppHost"
echo "============================================"
