import unittest
import tempfile
import os
from database.migrations import init_db
from services.authentication_service import AuthenticationService, hash_password, verify_password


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
        # Auto-cadastro de novo usuário (pelo botão da tela de Login)
        user, msg = self.auth_service.register_user(
            username="maria",
            full_name="Maria Souza",
            password="mariaPass123",
        )
        self.assertIsNotNone(user)
        self.assertEqual(user.username, "maria")
        self.assertEqual(user.full_name, "Maria Souza")
        self.assertEqual(user.role, "user")
        self.assertFalse(user.is_admin)
        self.assertTrue(user.is_active)

        # Autentica com as credenciais cadastradas
        auth_user, auth_msg = self.auth_service.authenticate("maria", "mariaPass123")
        self.assertIsNotNone(auth_user)

        # Tentativa de cadastrar o mesmo username novamente (deve falhar)
        dup, dup_msg = self.auth_service.register_user("maria", "Maria Duplicada", "outraSenha")
        self.assertIsNone(dup)
        self.assertIn("já está em uso", dup_msg)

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


if __name__ == "__main__":
    unittest.main()
