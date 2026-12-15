FROM mcr.microsoft.com/dotnet/aspnet@sha256:f833823e331b9f10b255241fcbda96e3ce939e2e09e539fc32f2e597c27cc42e
WORKDIR /app
COPY publish/ ./
LABEL org.opencontainers.image.source="https://github.com/Ekstrem/Chat" \
      org.opencontainers.image.revision="ddc4fd96cf363fabf574dfa49287597e6698b17a" \
      org.opencontainers.image.base.digest="sha256:f833823e331b9f10b255241fcbda96e3ce939e2e09e539fc32f2e597c27cc42e"
ENTRYPOINT ["dotnet", "Messages.Api.dll"]
