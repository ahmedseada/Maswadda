using Maswadda.Application.TestServers;

namespace Maswadda.Infrastructure.TestServers;

/// <summary>The user's nginx: what is taken of it, and the settings it gets for one run.</summary>
internal static class NginxFiles
{
    public const string Program = "nginx.exe";
    public const string CertificateFile = "server.crt";
    public const string KeyFile = "server.key";

    private const string Types = @"conf\mime.types";

    public static string? Problem(string? folder)
    {
        if (string.IsNullOrEmpty(folder))
        {
            return "The card needs nginx for Windows. Download it from nginx.org, unpack it, then choose its folder.";
        }

        return File.Exists(Path.Combine(folder, Program)) && File.Exists(Path.Combine(folder, Types)) ? null
            : "This is not the folder of nginx: it needs nginx.exe and conf\\mime.types. Choose the folder that was in the downloaded file.";
    }

    /// <summary>Copies the program and its list of file types. The user's own settings, logs and certificates stay where they are.</summary>
    public static void Copy(string from, string to)
    {
        foreach (string folder in new[] { "conf", "logs", "temp" })
        {
            Directory.CreateDirectory(Path.Combine(to, folder));
        }

        File.Copy(Path.Combine(from, Types), Path.Combine(to, Types));
        foreach (string file in Directory.EnumerateFiles(from, "*.dll").Append(Path.Combine(from, Program)))
        {
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        }
    }

    /// <summary>One server that takes every host name, so that the app's own rules by name are tested, too.</summary>
    /// <param name="port">In the box.</param>
    /// <param name="securePort">In the box; null without HTTPS.</param>
    /// <param name="outerSecurePort">On the PC, where HTTP is sent on to; null to send nothing on.</param>
    /// <param name="appPort">In the box; null for a static site.</param>
    /// <param name="networkPort">In the box, for what comes from the network: each connection begins with who it is from. Null when closed.</param>
    /// <param name="networkSecurePort">The same with HTTPS.</param>
    /// <param name="root">The folder of a static site, from nginx's own folder.</param>
    public static string Settings(string name, int port, int? securePort, int? outerSecurePort, int? appPort, string root, int? networkPort = null, int? networkSecurePort = null)
    {
        string body = appPort is { } app
            ? $$"""
                location / {
                  proxy_pass http://127.0.0.1:{{app}};
                  proxy_http_version 1.1;
                  proxy_set_header Host $http_host;
                  proxy_set_header Upgrade $http_upgrade;
                  proxy_set_header Connection $connection_upgrade;
                  proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
                  proxy_set_header X-Forwarded-Proto $scheme;
                  proxy_read_timeout 300s;
                }
            """
            : $"    root \"{root}\";\n    index index.html index.htm;";
        string http = outerSecurePort is { } secure ? $"    return 301 https://$host:{secure}$request_uri;" : body;

        // An app that trusts requests of its own PC must see that these are from another one.
        string who = networkPort is null ? string.Empty : "\n  set_real_ip_from 127.0.0.1;\n  real_ip_header proxy_protocol;";
        string network = networkPort is { } open ? $"\n    listen 127.0.0.1:{open} proxy_protocol default_server;" : string.Empty;
        string networkSecure = networkSecurePort is { } openSecure ? $"\n    listen 127.0.0.1:{openSecure} ssl proxy_protocol default_server;" : string.Empty;
        string https = securePort is null ? string.Empty : $$"""

              server {
                listen 127.0.0.1:{{securePort}} ssl default_server;{{networkSecure}}
                server_name {{name}}.localhost;
                ssl_certificate {{CertificateFile}};
                ssl_certificate_key {{KeyFile}};
            {{body}}
              }
            """;
        return $$"""
            daemon off;
            worker_processes 1;
            error_log logs/error.log warn;
            pid logs/nginx.pid;
            events { worker_connections 1024; }
            http {
              include mime.types;
              default_type application/octet-stream;
              log_format card '$status $request_method $scheme://$http_host$request_uri ${request_time}s';
              access_log logs/access.log card;
              server_names_hash_bucket_size 128;
              map $http_upgrade $connection_upgrade { default upgrade; '' ''; }{{who}}
              server {
                listen 127.0.0.1:{{port}} default_server;{{network}}
                server_name {{name}}.localhost;
            {{http}}
              }
            {{https}}
            }
            """;
    }
}
