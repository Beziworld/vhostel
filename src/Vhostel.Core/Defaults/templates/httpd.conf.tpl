ServerRoot "{{apache_dir}}"
Listen {{address}}:{{http_port}}
Listen {{address}}:{{https_port}} https
PidFile "{{run}}/apache-{{http_port}}.pid"
ErrorLog "{{logs}}/apache-error.log"
LogLevel warn
ServerName localhost
ServerTokens Prod
ServerSignature Off
ThreadsPerChild 64
AcceptFilter http none
AcceptFilter https none
EnableSendfile Off
Timeout 3600
ProxyTimeout 3600

LoadModule actions_module modules/mod_actions.so
LoadModule alias_module modules/mod_alias.so
LoadModule auth_basic_module modules/mod_auth_basic.so
LoadModule authn_core_module modules/mod_authn_core.so
LoadModule authn_file_module modules/mod_authn_file.so
LoadModule authz_core_module modules/mod_authz_core.so
LoadModule authz_groupfile_module modules/mod_authz_groupfile.so
LoadModule authz_host_module modules/mod_authz_host.so
LoadModule authz_user_module modules/mod_authz_user.so
LoadModule access_compat_module modules/mod_access_compat.so
LoadModule autoindex_module modules/mod_autoindex.so
LoadModule deflate_module modules/mod_deflate.so
LoadModule dir_module modules/mod_dir.so
LoadModule env_module modules/mod_env.so
LoadModule expires_module modules/mod_expires.so
LoadModule filter_module modules/mod_filter.so
LoadModule headers_module modules/mod_headers.so
LoadModule log_config_module modules/mod_log_config.so
LoadModule mime_module modules/mod_mime.so
LoadModule negotiation_module modules/mod_negotiation.so
LoadModule proxy_module modules/mod_proxy.so
LoadModule proxy_balancer_module modules/mod_proxy_balancer.so
LoadModule lbmethod_bybusyness_module modules/mod_lbmethod_bybusyness.so
LoadModule slotmem_shm_module modules/mod_slotmem_shm.so
LoadModule proxy_fcgi_module modules/mod_proxy_fcgi.so
LoadModule proxy_http_module modules/mod_proxy_http.so
LoadModule remoteip_module modules/mod_remoteip.so
LoadModule rewrite_module modules/mod_rewrite.so
LoadModule setenvif_module modules/mod_setenvif.so
LoadModule socache_shmcb_module modules/mod_socache_shmcb.so
LoadModule ssl_module modules/mod_ssl.so
LoadModule version_module modules/mod_version.so

TypesConfig conf/mime.types
DefaultRuntimeDir "{{run}}"
SSLSessionCache "shmcb:{{run}}/apache-ssl-{{http_port}}(512000)"
RemoteIPHeader X-Real-IP
RemoteIPInternalProxy 127.0.0.0/8
LogFormat "%a - %u %t \"%r\" %>s %b \"%{Referer}i\" \"%{User-Agent}i\"" combined

# mod_proxy_fcgi derives script paths from the address of the backend, which PHP for Windows cannot open.
# PATH_TRANSLATED is removed, because PHP would prefer it to SCRIPT_FILENAME after a rewrite.
ProxyFCGIBackendType GENERIC
ProxyFCGISetEnvIf "true" SCRIPT_FILENAME "%{DOCUMENT_ROOT}%{reqenv:SCRIPT_NAME}"
ProxyFCGISetEnvIf "true" !PATH_TRANSLATED
# PHP loses PATH_INFO after a rewrite when this variable is present.
ProxyFCGISetEnvIf "true" !REDIRECT_URL

<Directory "/">
    AllowOverride None
    Require all denied
</Directory>

{{user_http}}

{{sites}}
