BEGIN;
SELECT set_config('easycob.tenant_id','10000000-0000-0000-0000-000000000001',true);
DO $$ BEGIN
  IF current_user <> 'easycob_rls_test' OR (SELECT rolsuper OR rolbypassrls FROM pg_roles WHERE rolname = current_user) THEN RAISE EXCEPTION 'papel privilegiado'; END IF;
  IF (SELECT count(*) FROM products) <> 1 OR (SELECT count(*) FROM customers) <> 1 OR (SELECT count(*) FROM subscriptions) <> 1 OR (SELECT count(*) FROM charges) <> 1 OR (SELECT count(*) FROM portfolios) <> 1 THEN RAISE EXCEPTION 'isolamento de A falhou'; END IF;
  IF NOT EXISTS (SELECT 1 FROM products WHERE name = 'RLS A') OR EXISTS (SELECT 1 FROM products WHERE name = 'RLS B') THEN RAISE EXCEPTION 'acesso de A falhou'; END IF;
  BEGIN
    INSERT INTO products (id,tenant_id,name,default_price_cents,active) VALUES ('50000000-0000-0000-0000-000000000001','10000000-0000-0000-0000-000000000002','proibido',100,true);
    RAISE EXCEPTION 'escrita entre tenants permitida';
  EXCEPTION WHEN insufficient_privilege THEN NULL; END;
END $$;
SELECT set_config('easycob.tenant_id','10000000-0000-0000-0000-000000000002',true);
DO $$ BEGIN
  IF (SELECT count(*) FROM products) <> 1 OR (SELECT count(*) FROM customers) <> 1 OR (SELECT count(*) FROM subscriptions) <> 1 OR (SELECT count(*) FROM charges) <> 1 OR (SELECT count(*) FROM portfolios) <> 1 THEN RAISE EXCEPTION 'isolamento de B falhou'; END IF;
  IF NOT EXISTS (SELECT 1 FROM products WHERE name = 'RLS B') OR EXISTS (SELECT 1 FROM products WHERE name = 'RLS A') THEN RAISE EXCEPTION 'acesso de B falhou'; END IF;
END $$;
ROLLBACK;
SELECT 'RLS OK' AS resultado;
