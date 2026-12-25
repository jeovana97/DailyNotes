import unittest
import tempfile
import os
from database.migrations import init_db
from services.authentication_service import AuthenticationService, hash_password, verify_password
from utils.validators import format_cpf, validate_cpf


def _make_valid_cpf(nine_digits: str) -> str:
    """Gera um CPF matematicamente válido (11 dígitos) a partir de 9 dígitos base para testes."""
    d = [int(c) for c in nine_digits[:9]]
    s1 = sum(d[i] * (10 - i) for i in range(9))
    dv1 = 0 if (s1 * 10) % 11 == 10 else (s1 * 10) % 11
    d.append(dv1)
    s2 = sum(d[i] * (11 - i) for i in range(10))
    dv2 = 0 if (s2 * 10) % 11 == 10 else (s2 * 10) % 11
    d.append(dv2)
    return "".join(str(x) for x in d)


class TestAuthenticationService(unittest.TestCase):
    def setUp(self):
        self.temp_dir = tempfile.TemporaryDirectory()
        self.db_path = os.path.join(self.temp_dir.name, "test_auth.db")
        init_db(self.db_path)
        self.auth_service = AuthenticationService(db_path=self.db_path)

    def tearDown(self):
        self.temp_dir.cleanup()

    def test_initial_admin_creation(self):
        # 1. Banco começa sem usuários
        self.assertEqual(self.auth_service.count_users(), 0)

        # 2. Cria primeiro administrador
        admin, msg = self.auth_service.create_initial_admin("admin", "Administrador do Sistema", "senha1234")
        self.assertIsNotNone(admin)
        self.assertEqual(admin.username, "admin")
        self.assertTrue(admin.is_admin)
        self.assertTrue(admin.can_view_other_diaries)
        self.assertEqual(self.auth_service.count_users(), 1)

        # 3. Segunda tentativa deve falhar
        admin2, msg2 = self.auth_service.create_initial_admin("admin2", "Outro Admin", "senha1234")
        self.assertIsNone(admin2)

    def test_password_hash_security(self):
        raw_pass = "minhaSenhaForte2026"
        hashed = hash_password(raw_pass)

        # A senha nunca deve estar em texto puro
        self.assertNotIn(raw_pass, hashed)
        # O hash deve ser válido
        self.assertTrue(verify_password(raw_pass, hashed))
        # Senha incorreta deve falhar
        self.assertFalse(verify_password("senhaErrada", hashed))

    def test_user_authentication(self):
        admin, _ = self.auth_service.create_initial_admin("admin", "Admin", "senhaForte")

        # Login com sucesso
        user, msg = self.auth_service.authenticate("admin", "senhaForte")
        self.assertIsNotNone(user)
        self.assertEqual(user.username, "admin")

        # Login com senha incorreta
        user_err, msg_err = self.auth_service.authenticate("admin", "senhaIncorreta")
        self.assertIsNone(user_err)

        # Login com usuário inexistente
        user_none, _ = self.auth_service.authenticate("usuarioInexistente", "senhaForte")
        self.assertIsNone(user_none)

    def test_create_and_manage_users(self):
        admin, _ = self.auth_service.create_initial_admin("admin", "Admin", "adminPass")

        # Cria usuário comum
        colab, msg = self.auth_service.create_user(
            creator=admin,
            username="colaborador",
            full_name="Carlos Silva",
            password="userPass123",
            role="user",
            can_view_all_diaries=False,
        )
        self.assertIsNotNone(colab)
        self.assertEqual(colab.role, "user")
        self.assertFalse(colab.is_admin)
        self.assertFalse(colab.can_view_other_diaries)

        # Usuário comum tenta criar outro usuário (deve falhar)
        tentativa, msg_err = self.auth_service.create_user(
            creator=colab,
            username="outro",
            full_name="Outro Usuário",
            password="outraSenha123",
        )
        self.assertIsNone(tentativa)

    def test_update_password(self):
        admin, _ = self.auth_service.create_initial_admin("admin", "Admin", "senhaAntiga123")

        # Troca com senha atual errada
        ok, msg = self.auth_service.update_password(admin.id, "senhaErrada", "novaSenha123")
        self.assertFalse(ok)

        # Troca com senha atual correta
        ok, msg = self.auth_service.update_password(admin.id, "senhaAntiga123", "novaSenha123")
        self.assertTrue(ok)

        # Verifica se o login funciona com a nova senha
        user, _ = self.auth_service.authenticate("admin", "novaSenha123")
        self.assertIsNotNone(user)

    def test_theme_preference_persistence_on_relogin(self):
        admin, _ = self.auth_service.create_initial_admin("admin", "Admin", "senha1234")
        self.assertEqual(admin.theme_preference, "dark")

        # Usuário escolhe o Modo Claro
        self.assertTrue(self.auth_service.update_theme_preference(admin.id, "light"))
        self.assertEqual(self.auth_service.get_last_theme_preference(), "light")

        # Ao logar novamente, deve retornar 'light'
        relogged_user, _ = self.auth_service.authenticate("admin", "senha1234")
        self.assertIsNotNone(relogged_user)
        self.assertEqual(relogged_user.theme_preference, "light")

        # Usuário volta para o Modo Escuro
        self.assertTrue(self.auth_service.update_theme_preference(admin.id, "dark"))
        relogged_dark, _ = self.auth_service.authenticate("admin", "senha1234")
        self.assertEqual(relogged_dark.theme_preference, "dark")


    def test_register_user_self_service(self):
        cpf_maria = _make_valid_cpf("123456789")
        cpf_dup_user = _make_valid_cpf("987654321")

        # Auto-cadastro de usuário comum SEM CPF deve ser permitido (CPF opcional para não-admin)
        no_cpf, msg_no_cpf = self.auth_service.register_user(
            username="semcpf",
            full_name="Sem CPF",
            password="mariaPass123",
            cpf="",
        )
        self.assertIsNotNone(no_cpf, msg_no_cpf)
        self.assertEqual(no_cpf.role, "user")
        self.assertFalse(no_cpf.is_admin)
        self.assertFalse(no_cpf.has_cpf)
        self.assertEqual(no_cpf.masked_cpf, "")
        self.assertIsNotNone(self.auth_service.authenticate("semcpf", "mariaPass123")[0])

        # Se usuário comum preencher CPF no campo opcional, CPF inválido deve continuar sendo rejeitado
        bad_cpf, msg_bad_cpf = self.auth_service.register_user(
            username="cpfruim",
            full_name="CPF Ruim",
            password="mariaPass123",
            cpf="111.111.111-11",
        )
        self.assertIsNone(bad_cpf)
        self.assertIn("CPF inválido", msg_bad_cpf)

        # Auto-cadastro de novo usuário comum COM CPF válido opcional
        user, msg = self.auth_service.register_user(
            username="maria",
            full_name="Maria Souza",
            password="mariaPass123",
            cpf=format_cpf(cpf_maria),
        )
        self.assertIsNotNone(user)
        self.assertEqual(user.username, "maria")
        self.assertEqual(user.full_name, "Maria Souza")
        self.assertEqual(user.role, "user")
        self.assertFalse(user.is_admin)
        self.assertTrue(user.is_active)
        self.assertTrue(user.has_cpf)
        self.assertEqual(user.masked_cpf, f"•••.•••.•••-{cpf_maria[-2:]}")

        # Autentica com as credenciais cadastradas
        auth_user, auth_msg = self.auth_service.authenticate("maria", "mariaPass123")
        self.assertIsNotNone(auth_user)

        # Tentativa de cadastrar o mesmo username novamente (deve falhar)
        dup, dup_msg = self.auth_service.register_user(
            "maria", "Maria Duplicada", "outraSenha", cpf=cpf_dup_user
        )
        self.assertIsNone(dup)
        self.assertIn("já está em uso", dup_msg)

        # Tentativa de cadastrar outro usuário com o mesmo CPF (deve falhar com mensagem neutra anti-enumeração)
        dup_c, dup_c_msg = self.auth_service.register_user(
            "maria2", "Outra Maria", "outraSenha", cpf=cpf_maria
        )
        self.assertIsNone(dup_c)
        self.assertNotIn("já está cadastrado", dup_c_msg.lower())

    def test_cpf_required_only_for_admin_role(self):
        """Valida que somente o perfil Administrador exige CPF obrigatório (criação e promoção)."""
        cpf_admin1 = _make_valid_cpf("112233445")
        cpf_admin2 = _make_valid_cpf("223344556")
        cpf_promoted = _make_valid_cpf("334455667")

        # 1. Admin inicial com require_cpf=True rejeita CPF vazio
        bad_init, msg_init = self.auth_service.create_initial_admin(
            "admin_sem", "Admin Sem CPF", "Admin@123", cpf="", require_cpf=True
        )
        self.assertIsNone(bad_init)
        self.assertIn("obrigatório", msg_init.lower())

        admin, _ = self.auth_service.create_initial_admin(
            "admin_ok", "Admin Principal", "Admin@123", cpf=format_cpf(cpf_admin1), require_cpf=True
        )
        self.assertIsNotNone(admin)
        self.assertTrue(admin.is_admin)
        self.assertTrue(admin.has_cpf)

        # 2. create_user: novo Administrador exige CPF por padrão
        admin_no_cpf, msg_admin_no_cpf = self.auth_service.create_user(
            creator=admin,
            username="novo_admin_sem_cpf",
            full_name="Novo Admin Sem CPF",
            password="Senha@123",
            role="admin",
            cpf="",
        )
        self.assertIsNone(admin_no_cpf)
        self.assertIn("obrigatório", msg_admin_no_cpf.lower())

        # Novo Administrador com CPF válido -> sucesso
        admin2, msg_admin2 = self.auth_service.create_user(
            creator=admin,
            username="novo_admin_ok",
            full_name="Novo Admin OK",
            password="Senha@123",
            role="admin",
            cpf=format_cpf(cpf_admin2),
        )
        self.assertIsNotNone(admin2, msg_admin2)
        self.assertTrue(admin2.is_admin)
        self.assertTrue(admin2.has_cpf)

        # 3. create_user: usuário comum aceita CPF vazio ("") sem bloqueio
        common_no_cpf, msg_common = self.auth_service.create_user(
            creator=admin,
            username="comum_sem_cpf",
            full_name="Usuário Comum",
            password="User@123",
            role="user",
            cpf="",
        )
        self.assertIsNotNone(common_no_cpf, msg_common)
        self.assertFalse(common_no_cpf.is_admin)
        self.assertFalse(common_no_cpf.has_cpf)
        self.assertIsNotNone(self.auth_service.authenticate("comum_sem_cpf", "User@123")[0])

        # Usuário comum com CPF malformado no campo opcional -> rejeitado
        common_bad_cpf, _ = self.auth_service.create_user(
            creator=admin,
            username="comum_cpf_invalido",
            full_name="Usuário CPF Inválido",
            password="User@123",
            role="user",
            cpf="123.456.789-00",
        )
        self.assertIsNone(common_bad_cpf)

        # 4. Promover usuário comum sem CPF para Administrador com require_cpf_for_admin=True -> bloqueado
        ok_prom, msg_prom = self.auth_service.update_user_permissions(
            requester=admin,
            target_user_id=common_no_cpf.id,
            role="admin",
            can_view_all_diaries=False,
            is_active=True,
            require_cpf_for_admin=True,
        )
        self.assertFalse(ok_prom)
        self.assertIn("obrigatório", msg_prom.lower())

        # Após vincular CPF válido, a promoção para Administrador é permitida
        updated_u, _ = self.auth_service.set_user_cpf(common_no_cpf.id, format_cpf(cpf_promoted), requester=admin)
        self.assertIsNotNone(updated_u)
        ok_prom2, _ = self.auth_service.update_user_permissions(
            requester=admin,
            target_user_id=common_no_cpf.id,
            role="admin",
            can_view_all_diaries=True,
            is_active=True,
            require_cpf_for_admin=True,
        )
        self.assertTrue(ok_prom2)

    def test_saved_login_credentials_service_and_protection(self):
        from database.connection import get_connection

        admin, _ = self.auth_service.create_initial_admin("admin", "Admin", "MinhaSenh@123")
        colab, _ = self.auth_service.create_user(
            creator=admin,
            username="colab",
            full_name="Colaborador",
            password="colabPass123",
        )

        # Sem flag marcada, nada é retornado
        self.assertEqual(self.auth_service.get_saved_login_credentials(), (False, "", ""))

        # Salva credenciais do admin
        self.assertTrue(self.auth_service.save_login_credentials("admin", "MinhaSenh@123"))

        # Verifica no banco que a senha NÃO fica armazenada em texto puro
        conn = get_connection(self.db_path)
        try:
            row = conn.execute("SELECT * FROM login_credentials WHERE id = 1").fetchone()
            self.assertEqual(row["remember_enabled"], 1)
            self.assertEqual(row["username"], "admin")
            self.assertNotIn("MinhaSenh@123", row["password_protected"])
            if os.name == "nt":
                self.assertTrue(row["password_protected"].startswith("dpapi:"))
        finally:
            conn.close()

        # Recupera credenciais válidas
        self.assertEqual(
            self.auth_service.get_saved_login_credentials(),
            (True, "admin", "MinhaSenh@123"),
        )

        # Ao trocar a própria senha, a senha salva é sincronizada automaticamente
        ok, _ = self.auth_service.update_password(admin.id, "MinhaSenh@123", "NovaSenh@456")
        self.assertTrue(ok)
        self.assertEqual(
            self.auth_service.get_saved_login_credentials(),
            (True, "admin", "NovaSenh@456"),
        )

        # Ao salvar credenciais do colaborador e o admin redefinir a senha dele, limpa os dados salvos
        self.assertTrue(self.auth_service.save_login_credentials("colab", "colabPass123"))
        ok_reset, _ = self.auth_service.admin_reset_password(admin, colab.id, "resetada123")
        self.assertTrue(ok_reset)
        self.assertEqual(self.auth_service.get_saved_login_credentials(), (False, "", ""))

        # Ao salvar credenciais e desativar ou excluir o usuário, não retorna credenciais
        self.assertTrue(self.auth_service.save_login_credentials("colab", "resetada123"))
        self.assertTrue(
            self.auth_service.update_user_permissions(admin, colab.id, "user", False, is_active=False)[0]
        )
        self.assertEqual(self.auth_service.get_saved_login_credentials(), (False, "", ""))

        # Limpeza explícita
        self.assertTrue(self.auth_service.save_login_credentials("admin", "NovaSenh@456"))
        self.assertTrue(self.auth_service.clear_saved_login_credentials())
        self.assertEqual(self.auth_service.get_saved_login_credentials(), (False, "", ""))

    def test_login_view_remember_credentials_flag_behavior(self):
        import customtkinter as ctk
        from views.login_view import LoginView

        self.auth_service.create_initial_admin("jeovana", "Jeovana", "Segredo#2026")
        logged_users = []

        root = ctk.CTk()
        root.withdraw()
        try:
            # 1. Primeira abertura sem flag marcada: campos vazios e checkbox desmarcada
            lv1 = LoginView(root, self.auth_service, on_login_success=logged_users.append)
            lv1.pack(fill="both", expand=True)
            root.update()
            self.assertFalse(lv1.remember_credentials_var.get())
            self.assertEqual(lv1.entry_username.get(), "")
            self.assertEqual(lv1.entry_password.get(), "")

            # 2. Login SEM marcar a flag: não salva os dados para a próxima abertura
            lv1.entry_username.insert(0, "jeovana")
            lv1.entry_password.insert(0, "Segredo#2026")
            lv1._handle_login()
            self.assertEqual(len(logged_users), 1)
            lv1.destroy()

            lv2 = LoginView(root, self.auth_service, on_login_success=logged_users.append)
            lv2.pack(fill="both", expand=True)
            root.update()
            self.assertFalse(lv2.remember_credentials_var.get())
            self.assertEqual(lv2.entry_username.get(), "")
            self.assertEqual(lv2.entry_password.get(), "")

            # 3. Tentativa com senha incorreta + flag marcada: falha e NÃO salva credenciais
            lv2.entry_username.insert(0, "jeovana")
            lv2.entry_password.insert(0, "SenhaErrada")
            lv2.remember_credentials_var.set(True)
            lv2._handle_login()
            self.assertEqual(len(logged_users), 1)
            self.assertEqual(self.auth_service.get_saved_login_credentials(), (False, "", ""))

            # 4. Login com senha correta + flag MARCADA: salva dados e preenche ao reabrir o app
            lv2.entry_password.delete(0, "end")
            lv2.entry_password.insert(0, "Segredo#2026")
            lv2.remember_credentials_var.set(True)
            lv2._handle_login()
            self.assertEqual(len(logged_users), 2)
            lv2.destroy()

            lv3 = LoginView(root, self.auth_service, on_login_success=logged_users.append)
            lv3.pack(fill="both", expand=True)
            root.update()
            self.assertTrue(lv3.remember_credentials_var.get())
            self.assertEqual(lv3.entry_username.get(), "jeovana")
            self.assertEqual(lv3.entry_password.get(), "Segredo#2026")
            self.assertEqual(lv3.entry_password.cget("show"), "•")

            # 5. Desmarcar a flag na tela de login apaga os dados salvos imediatamente
            lv3.remember_credentials_var.set(False)
            lv3._on_remember_toggled()
            lv3.destroy()

            lv4 = LoginView(root, self.auth_service, on_login_success=logged_users.append)
            lv4.pack(fill="both", expand=True)
            root.update()
            self.assertFalse(lv4.remember_credentials_var.get())
            self.assertEqual(lv4.entry_username.get(), "")
            self.assertEqual(lv4.entry_password.get(), "")
            lv4.destroy()
        finally:
            try:
                root.destroy()
            except Exception:
                pass

    def test_cpf_validation_and_mask_rules(self):
        cpf_ok = _make_valid_cpf("529982247")
        ok, digits, err = validate_cpf(format_cpf(cpf_ok))
        self.assertTrue(ok)
        self.assertEqual(digits, cpf_ok)
        self.assertEqual(err, "")

        # Também aceita somente dígitos
        ok2, digits2, _ = validate_cpf(cpf_ok)
        self.assertTrue(ok2)
        self.assertEqual(digits2, cpf_ok)

        # Rejeita vazio, dígitos repetidos, tamanho incorreto, DV incorreto e letras
        for invalid in ("", "   ", "000.000.000-00", "11111111111", "123.456.789-00", "12345", "abc.def.ghi-jk"):
            v, _, msg = validate_cpf(invalid)
            self.assertFalse(v, f"CPF inválido foi aceito: {invalid}")
            self.assertTrue(bool(msg))

        # Valida formatação automática da máscara 000.000.000-00 em digitação/colagem
        from utils.input_masks import format_cpf_digits, normalize_pasted_cpf
        self.assertEqual(format_cpf_digits("52998224725"), "529.982.247-25")
        self.assertEqual(format_cpf_digits("529", trailing_sep=True), "529.")
        self.assertEqual(format_cpf_digits("529982", trailing_sep=True), "529.982.")
        self.assertEqual(format_cpf_digits("529982247", trailing_sep=True), "529.982.247-")
        self.assertEqual(normalize_pasted_cpf("52998224725"), "529.982.247-25")

    def test_cpf_password_recovery_security_anti_enumeration_and_rate_limit(self):
        from database.connection import get_connection
        from services.diary_service import DiaryService

        cpf_admin = _make_valid_cpf("390533447")
        cpf_user = _make_valid_cpf("714287938")
        cpf_other = _make_valid_cpf("456123789")

        # 1. Admin inicial com CPF obrigatório e usuário legado SEM CPF (nunca atribui automaticamente)
        admin, _ = self.auth_service.create_initial_admin(
            "admin_cpf", "Admin CPF", "SenhaAntiga#1", cpf=cpf_admin, require_cpf=True
        )
        self.assertIsNotNone(admin)
        self.assertTrue(admin.has_cpf)
        self.assertTrue(self.auth_service.update_theme_preference(admin.id, "light"))
        self.assertTrue(self.auth_service.save_login_credentials("admin_cpf", "SenhaAntiga#1"))

        diary_service = DiaryService(db_path=self.db_path)
        diary_service.save_entry(admin.id, "2026-12-07", "Anotação importante preservada")

        legacy_user, _ = self.auth_service.create_user(
            creator=admin,
            username="legado",
            full_name="Usuário Existente",
            password="SenhaLegado#1",
        )
        self.assertIsNotNone(legacy_user)
        self.assertFalse(legacy_user.has_cpf)

        inactive_user, _ = self.auth_service.create_user(
            creator=admin,
            username="inativo",
            full_name="Usuário Inativo",
            password="SenhaInativo#1",
            is_active=False,
            cpf=cpf_other,
            require_cpf=True,
        )
        self.assertIsNotNone(inactive_user)

        # Verifica no banco que o CPF NUNCA é armazenado em texto puro
        conn = get_connection(self.db_path)
        try:
            row = conn.execute("SELECT * FROM users WHERE id = ?", (admin.id,)).fetchone()
            self.assertNotIn(cpf_admin, str(row["cpf_hash"]))
            self.assertNotIn(cpf_admin, str(row["cpf_lookup_digest"]))
            self.assertEqual(row["cpf_last2"], cpf_admin[-2:])
        finally:
            conn.close()

        # 2. Anti-enumeração: respostas idênticas para usuário inexistente, sem CPF, inativo e CPF incorreto
        tok1, msg_nonexistent = self.auth_service.verify_password_recovery_identity("nao_existe", cpf_admin)
        tok2, msg_no_cpf = self.auth_service.verify_password_recovery_identity("legado", cpf_user)
        tok3, msg_inactive = self.auth_service.verify_password_recovery_identity("inativo", cpf_other)
        tok4, msg_wrong_cpf = self.auth_service.verify_password_recovery_identity("admin_cpf", cpf_user)
        self.assertIsNone(tok1)
        self.assertIsNone(tok2)
        self.assertIsNone(tok3)
        self.assertIsNone(tok4)
        self.assertEqual(msg_nonexistent, msg_no_cpf)
        self.assertEqual(msg_no_cpf, msg_inactive)
        self.assertEqual(msg_inactive, msg_wrong_cpf)

        # 3. Usuário legado vincula seu próprio CPF -> habilita recuperação de senha
        updated_legacy, msg_bind = self.auth_service.set_user_cpf(
            user_id=legacy_user.id,
            cpf=format_cpf(cpf_user),
            requester=legacy_user,
        )
        self.assertIsNotNone(updated_legacy)
        self.assertTrue(updated_legacy.has_cpf)
        self.assertIn("habilitada", msg_bind.lower())

        # Impede duplicar CPF já vinculado a outro usuário
        dup_bind, _ = self.auth_service.set_user_cpf(
            user_id=legacy_user.id,
            cpf=cpf_admin,
            requester=legacy_user,
        )
        self.assertIsNone(dup_bind)

        # 4. Recuperação de senha com sucesso para admin_cpf
        token, msg_ok = self.auth_service.verify_password_recovery_identity("admin_cpf", format_cpf(cpf_admin))
        self.assertIsNotNone(token)
        self.assertNotIn("SenhaAntiga#1", msg_ok)

        ok_reset, msg_reset = self.auth_service.complete_password_recovery(token, "NovaSenha#2026")
        self.assertTrue(ok_reset, msg_reset)
        self.assertNotIn("SenhaAntiga#1", msg_reset)

        # Token é de uso único (reuso deve falhar)
        ok_reuse, _ = self.auth_service.complete_password_recovery(token, "OutraSenha#99")
        self.assertFalse(ok_reuse)

        # Senha antiga deixa de funcionar e nova senha funciona
        self.assertIsNone(self.auth_service.authenticate("admin_cpf", "SenhaAntiga#1")[0])
        relogged, _ = self.auth_service.authenticate("admin_cpf", "NovaSenha#2026")
        self.assertIsNotNone(relogged)

        # Nenhum outro dado ou configuração foi alterado pela redefinição de senha
        self.assertEqual(relogged.full_name, "Admin CPF")
        self.assertEqual(relogged.role, "admin")
        self.assertTrue(relogged.can_view_all_diaries)
        self.assertTrue(relogged.is_active)
        self.assertEqual(relogged.theme_preference, "light")
        self.assertTrue(relogged.has_cpf)
        self.assertEqual(relogged.masked_cpf, admin.masked_cpf)
        self.assertEqual(
            diary_service.get_entry_by_date(admin.id, "2026-12-07").content,
            "Anotação importante preservada",
        )
        # Credenciais salvas antigas foram limpas por segurança
        self.assertEqual(self.auth_service.get_saved_login_credentials(), (False, "", ""))

        # 5. Proteção persistente contra tentativas repetidas (rate limiting sobrevive nova instância)
        # Nota: 'legado' já teve 1 tentativa falha no passo 2 (isolada da recuperação de 'admin_cpf')
        wrong_cpf = _make_valid_cpf("888777666")
        triggered_lock = False
        for _ in range(AuthenticationService.RECOVERY_MAX_ATTEMPTS_PER_USER):
            t_fail, m_fail = self.auth_service.verify_password_recovery_identity("legado", wrong_cpf)
            self.assertIsNone(t_fail)
            if "aguarde" in m_fail.lower():
                triggered_lock = True
        self.assertTrue(triggered_lock)

        # Nova instância (simulando reabertura do app) mantém bloqueio mesmo informando o CPF correto!
        fresh_auth = AuthenticationService(db_path=self.db_path)
        t_blocked, m_blocked = fresh_auth.verify_password_recovery_identity("legado", cpf_user)
        self.assertIsNone(t_blocked)
        self.assertIn("aguarde", m_blocked.lower())
        mode_locked, msg_locked = fresh_auth.check_password_recovery_requirement("legado")
        self.assertEqual(mode_locked, "locked")
        self.assertIn("aguarde", msg_locked.lower())

    def test_ui_forgot_password_and_existing_user_cpf_registration(self):
        import customtkinter as ctk
        from views.login_view import LoginView
        from views.main_window import MainWindow, RegisterCpfDialog

        cpf_user = _make_valid_cpf("246813579")
        cpf_legacy = _make_valid_cpf("135792468")

        # Cria Administrador inicial SEM CPF (simulando conta legada pré-existente)
        legacy_admin, _ = self.auth_service.create_initial_admin("antigo", "Admin Antigo", "Velha@123")
        self.assertFalse(legacy_admin.has_cpf)
        self.assertTrue(legacy_admin.is_admin)

        # --- A) UI de auto-cadastro (CPF opcional para usuário comum) + fluxo condicional "Esqueci minha senha" ---
        root = ctk.CTk()
        root.withdraw()
        try:
            lv = LoginView(root, self.auth_service, on_login_success=lambda _u: None)
            lv.pack(fill="both", expand=True)
            root.update()

            # Botão "Esqueci minha senha" visível na tela de login
            self.assertTrue(hasattr(lv, "btn_forgot_password"))

            # 1. Auto-cadastro de usuário comum SEM CPF -> permitido sem bloqueio
            lv._build_register_ui()
            root.update()
            lv.entry_reg_fullname.insert(0, "Usuário Comum Sem CPF")
            lv.entry_reg_user.insert(0, "comum_sem_cpf_ui")
            lv.entry_reg_pass.insert(0, "Senha@111")
            lv.entry_reg_confirm.insert(0, "Senha@111")
            lv._handle_register_user()
            root.update()
            self.assertEqual(lv.entry_username.get(), "comum_sem_cpf_ui")
            common_no_cpf_user, _ = self.auth_service.authenticate("comum_sem_cpf_ui", "Senha@111")
            self.assertIsNotNone(common_no_cpf_user)
            self.assertFalse(common_no_cpf_user.has_cpf)

            # 2. Auto-cadastro de usuário comum com CPF inválido -> bloqueado; com CPF válido -> sucesso
            lv._build_register_ui()
            root.update()
            lv.entry_reg_fullname.insert(0, "Nova Usuária")
            lv.entry_reg_user.insert(0, "novausuaria")
            lv.entry_reg_cpf.insert(0, "111.111.111-11")
            lv.entry_reg_pass.insert(0, "Senha@111")
            lv.entry_reg_confirm.insert(0, "Senha@111")
            lv._handle_register_user()
            self.assertIn("cpf inválido", lv.lbl_error.cget("text").lower())

            lv.entry_reg_cpf.delete(0, "end")
            lv.entry_reg_cpf.insert(0, format_cpf(cpf_user))
            lv._handle_register_user()
            root.update()
            self.assertEqual(lv.entry_username.get(), "novausuaria")

            # 3. "Esqueci minha senha" para usuário comum SEM CPF -> NÃO pede CPF e orienta contatar Administrador
            lv.entry_username.delete(0, "end")
            lv.entry_username.insert(0, "comum_sem_cpf_ui")
            lv._open_forgot_password_flow()
            root.update()
            self.assertEqual(lv.entry_rec_user.get(), "comum_sem_cpf_ui")
            self.assertFalse(hasattr(lv, "entry_rec_cpf") and lv.entry_rec_cpf.winfo_exists())

            lv._handle_check_recovery_user()
            root.update()
            self.assertFalse(hasattr(lv, "entry_rec_cpf") and lv.entry_rec_cpf.winfo_exists())
            self.assertIn("administrador", lv.lbl_error.cget("text").lower())

            # 4. "Esqueci minha senha" para usuário comum COM CPF -> solicita CPF e valida normalmente
            lv.entry_rec_user.delete(0, "end")
            lv.entry_rec_user.insert(0, "novausuaria")
            lv._handle_check_recovery_user()
            root.update()
            self.assertTrue(hasattr(lv, "entry_rec_cpf") and lv.entry_rec_cpf.winfo_exists())

            # CPF incorreto -> mensagem genérica de não validação
            lv.entry_rec_cpf.insert(0, format_cpf(cpf_legacy))
            lv._handle_verify_recovery_identity()
            root.update()
            self.assertIn("não foram validados", lv.lbl_error.cget("text").lower())

            # CPF correto -> avança para cadastro de nova senha sem exibir senha antiga
            lv.entry_rec_cpf.delete(0, "end")
            lv.entry_rec_cpf.insert(0, format_cpf(cpf_user))
            lv._handle_verify_recovery_identity()
            root.update()
            self.assertTrue(hasattr(lv, "entry_rec_new_pass"))
            self.assertNotIn("Senha@111", lv.lbl_rst_sub.cget("text"))

            lv.entry_rec_new_pass.insert(0, "NovaSenha@999")
            lv.entry_rec_confirm_pass.insert(0, "NovaSenha@999")
            lv._handle_complete_password_recovery()
            root.update()

            # Voltou para a tela de login com sucesso e nova senha funciona
            self.assertIn("redefinida com sucesso", lv.lbl_error.cget("text").lower())
            self.assertIsNotNone(self.auth_service.authenticate("novausuaria", "NovaSenha@999")[0])
            self.assertIsNone(self.auth_service.authenticate("novausuaria", "Senha@111")[0])
            lv.destroy()
        finally:
            try:
                root.destroy()
            except Exception:
                pass

        # --- B) MainWindow: usuário comum sem CPF NÃO tem prompt/bloqueio; Admin sem CPF vê pendência obrigatória ---
        app = MainWindow(db_path=self.db_path)
        try:
            app.withdraw()
            app.update()

            # Login do usuário comum sem CPF -> sem popup automático e sem alerta obrigatório
            app._on_login_success(common_no_cpf_user, prompt_cpf=True)
            app.update()
            self.assertIsNone(app._cpf_prompt_job)
            self.assertFalse(app.current_user.has_cpf)
            self.assertNotIn("obrigatório", app.lbl_cpf_status.cget("text").lower())
            self.assertIn("não informado", app.lbl_cpf_status.cget("text").lower())

            # Login do Administrador legado sem CPF -> agenda prompt e exibe pendência obrigatória
            app._on_login_success(legacy_admin, prompt_cpf=True)
            app.update()
            self.assertIsNotNone(app._cpf_prompt_job)
            self.assertFalse(app.current_user.has_cpf)
            self.assertIn("obrigatório", app.lbl_cpf_status.cget("text").lower())

            # Abre RegisterCpfDialog sem wait bloqueante, preenche e salva
            dlg = RegisterCpfDialog(app, app.current_user, app.auth_service, wait=False)
            app.update()
            dlg.entry_cpf.insert(0, format_cpf(cpf_legacy))
            dlg.entry_cpf_confirm.insert(0, format_cpf(cpf_legacy))
            dlg._on_save()
            app.update()

            self.assertIsNotNone(dlg.updated_user)
            app.current_user = dlg.updated_user
            app._refresh_user_cpf_ui()
            app.update()

            self.assertTrue(app.current_user.has_cpf)
            self.assertIn(cpf_legacy[-2:], app.lbl_cpf_status.cget("text"))

            # Agora a recuperação de senha via CPF está habilitada para a conta legada de Administrador!
            tok, _ = self.auth_service.verify_password_recovery_identity("antigo", cpf_legacy)
            self.assertIsNotNone(tok)
        finally:
            app.destroy()

    def test_legacy_user_without_cpf_recovery_via_111_key_requires_real_cpf_then_resets(self):
        import customtkinter as ctk
        from services.diary_service import DiaryService
        from views.login_view import LoginView

        cpf_admin = _make_valid_cpf("612345789")
        cpf_real_legacy1 = _make_valid_cpf("741852963")
        cpf_real_legacy2 = _make_valid_cpf("852963741")

        # 1. Cria admin COM CPF, dois admins legados SEM CPF, um usuário comum SEM CPF e um admin inativo SEM CPF
        admin, _ = self.auth_service.create_initial_admin(
            "admin_com_cpf", "Admin Com CPF", "Admin@123", cpf=cpf_admin, require_cpf=True
        )
        legacy_admin1, _ = self.auth_service.create_user(
            creator=admin,
            username="admin_sem_cpf_1",
            full_name="Admin Sem CPF 1",
            password="Esquecida#1",
            role="admin",
            require_cpf=False,
        )
        legacy_admin2, _ = self.auth_service.create_user(
            creator=admin,
            username="admin_sem_cpf_2",
            full_name="Admin Sem CPF 2",
            password="Esquecida#2",
            role="admin",
            require_cpf=False,
        )
        common_no_cpf, _ = self.auth_service.create_user(
            creator=admin,
            username="comum_sem_cpf",
            full_name="Usuário Comum Sem CPF",
            password="Comum#123",
            role="user",
        )
        inactive_admin_no_cpf, _ = self.auth_service.create_user(
            creator=admin,
            username="inativo_sem_cpf",
            full_name="Admin Inativo Sem CPF",
            password="Inativo#1",
            role="admin",
            is_active=False,
            require_cpf=False,
        )
        self.assertFalse(legacy_admin1.has_cpf)
        self.assertFalse(legacy_admin2.has_cpf)
        self.assertFalse(common_no_cpf.has_cpf)
        self.assertFalse(inactive_admin_no_cpf.has_cpf)
        self.assertTrue(self.auth_service.update_theme_preference(legacy_admin1.id, "light"))
        diary_svc = DiaryService(db_path=self.db_path)
        diary_svc.save_entry(legacy_admin1.id, "2026-12-07", "Diário preservado no reset via 111")

        # 2. Para usuário comum sem CPF, NÃO solicita CPF (orienta reset pelo Admin) e 111.111.111-11 NÃO funciona
        mode_common, msg_common_rec = self.auth_service.check_password_recovery_requirement("comum_sem_cpf")
        self.assertEqual(mode_common, "admin_reset_required")
        self.assertIn("administrador", msg_common_rec.lower())
        t_common_111, m_common_111 = self.auth_service.verify_password_recovery_identity(
            "comum_sem_cpf", "111.111.111-11"
        )
        self.assertIsNone(t_common_111)

        # Para conta que JÁ TEM CPF, conta inexistente ou inativa, 111.111.111-11 também NÃO funciona (mensagens iguais)
        t_has_cpf, m_has_cpf = self.auth_service.verify_password_recovery_identity("admin_com_cpf", "111.111.111-11")
        t_ghost, m_ghost = self.auth_service.verify_password_recovery_identity("fantasma", "111.111.111-11")
        t_inact, m_inact = self.auth_service.verify_password_recovery_identity("inativo_sem_cpf", "111.111.111-11")
        self.assertIsNone(t_has_cpf)
        self.assertIsNone(t_ghost)
        self.assertIsNone(t_inact)
        self.assertEqual(m_has_cpf, m_ghost)
        self.assertEqual(m_ghost, m_inact)
        self.assertEqual(m_inact, m_common_111)

        # 3. Para conta de Administrador legado SEM CPF: 111.111.111-11 emite token que EXIGE cadastro de CPF verdadeiro
        mode_leg1, _ = self.auth_service.check_password_recovery_requirement("admin_sem_cpf_1")
        self.assertEqual(mode_leg1, "require_cpf")
        tok, msg_step1 = self.auth_service.verify_password_recovery_identity("admin_sem_cpf_1", "111.111.111-11")
        self.assertIsNotNone(tok, msg_step1)
        self.assertTrue(self.auth_service.recovery_token_requires_cpf(tok))

        # Tentar pular o cadastro do CPF real e ir direto para nova senha -> BLOQUEADO
        ok_bypass, msg_bypass = self.auth_service.complete_password_recovery(tok, "NovaSenha@1")
        self.assertFalse(ok_bypass)
        self.assertIn("cpf", msg_bypass.lower())

        # Tentar cadastrar 111.111.111-11 como CPF verdadeiro -> BLOQUEADO
        ok_fake, _ = self.auth_service.bind_cpf_in_password_recovery(tok, "111.111.111-11")
        self.assertFalse(ok_fake)

        # Tentar cadastrar CPF já vinculado a outro usuário -> BLOQUEADO
        ok_dup, _ = self.auth_service.bind_cpf_in_password_recovery(tok, cpf_admin)
        self.assertFalse(ok_dup)

        # Cadastra o CPF verdadeiro e depois redefine a senha
        ok_bind, _ = self.auth_service.bind_cpf_in_password_recovery(tok, format_cpf(cpf_real_legacy1))
        self.assertTrue(ok_bind)
        self.assertFalse(self.auth_service.recovery_token_requires_cpf(tok))

        ok_done, msg_done = self.auth_service.complete_password_recovery(tok, "NovaSenha#777")
        self.assertTrue(ok_done, msg_done)

        # Login funciona com nova senha, CPF está vinculado e demais dados foram preservados
        self.assertIsNone(self.auth_service.authenticate("admin_sem_cpf_1", "Esquecida#1")[0])
        logged, _ = self.auth_service.authenticate("admin_sem_cpf_1", "NovaSenha#777")
        self.assertIsNotNone(logged)
        self.assertTrue(logged.has_cpf)
        self.assertEqual(logged.masked_cpf, f"•••.•••.•••-{cpf_real_legacy1[-2:]}")
        self.assertEqual(logged.theme_preference, "light")
        self.assertEqual(
            diary_svc.get_entry_by_date(legacy_admin1.id, "2026-12-07").content,
            "Diário preservado no reset via 111",
        )

        # Depois do CPF cadastrado, 111.111.111-11 NUNCA MAIS funciona para essa conta!
        t_again, _ = self.auth_service.verify_password_recovery_identity("admin_sem_cpf_1", "111.111.111-11")
        self.assertIsNone(t_again)
        # Já o CPF verdadeiro cadastrado funciona normalmente nas futuras recuperações!
        t_real, _ = self.auth_service.verify_password_recovery_identity(
            "admin_sem_cpf_1", format_cpf(cpf_real_legacy1)
        )
        self.assertIsNotNone(t_real)
        self.assertFalse(self.auth_service.recovery_token_requires_cpf(t_real))

        # 4. Fluxo completo na interface gráfica (LoginView) para admin_sem_cpf_2
        root = ctk.CTk()
        root.withdraw()
        try:
            lv = LoginView(root, self.auth_service, on_login_success=lambda _u: None)
            lv.pack(fill="both", expand=True)
            root.update()

            lv._open_forgot_password_flow()
            root.update()
            lv.entry_rec_user.insert(0, "admin_sem_cpf_2")
            lv._handle_check_recovery_user()
            root.update()

            lv.entry_rec_cpf.insert(0, "111.111.111-11")
            lv._handle_verify_recovery_identity()
            root.update()

            # Deve estar na etapa de cadastro obrigatório do CPF verdadeiro
            self.assertTrue(hasattr(lv, "entry_rec_new_cpf"))

            # Tentar informar 111.111.111-11 novamente como CPF verdadeiro é rejeitado na UI
            lv.entry_rec_new_cpf.insert(0, "111.111.111-11")
            lv.entry_rec_confirm_cpf.insert(0, "111.111.111-11")
            lv._handle_bind_cpf_in_recovery()
            root.update()
            self.assertIn("cpf inválido", lv.lbl_error.cget("text").lower())

            # Informa e confirma o CPF verdadeiro -> avança para cadastro de nova senha
            lv.entry_rec_new_cpf.delete(0, "end")
            lv.entry_rec_confirm_cpf.delete(0, "end")
            lv.entry_rec_new_cpf.insert(0, format_cpf(cpf_real_legacy2))
            lv.entry_rec_confirm_cpf.insert(0, format_cpf(cpf_real_legacy2))
            lv._handle_bind_cpf_in_recovery()
            root.update()

            self.assertTrue(hasattr(lv, "entry_rec_new_pass"))
            lv.entry_rec_new_pass.insert(0, "ResetUI@2026")
            lv.entry_rec_confirm_pass.insert(0, "ResetUI@2026")
            lv._handle_complete_password_recovery()
            root.update()

            self.assertIn("cpf cadastrado e senha redefinida", lv.lbl_error.cget("text").lower())
            logged2, _ = self.auth_service.authenticate("admin_sem_cpf_2", "ResetUI@2026")
            self.assertIsNotNone(logged2)
            self.assertTrue(logged2.has_cpf)
            self.assertEqual(logged2.masked_cpf, f"•••.•••.•••-{cpf_real_legacy2[-2:]}")
            lv.destroy()
        finally:
            try:
                root.destroy()
            except Exception:
                pass


if __name__ == "__main__":
    unittest.main()
