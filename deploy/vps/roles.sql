\getenv api_password PG_API
\getenv worker_password PG_WORKER
CREATE ROLE easycob_api LOGIN PASSWORD :'api_password';
CREATE ROLE easycob_worker LOGIN BYPASSRLS PASSWORD :'worker_password';
GRANT CONNECT ON DATABASE easycob TO easycob_api, easycob_worker;
GRANT USAGE ON SCHEMA public TO easycob_api, easycob_worker;
ALTER DEFAULT PRIVILEGES FOR ROLE postgres IN SCHEMA public
    GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO easycob_api, easycob_worker;
