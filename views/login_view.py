import os
import tkinter as tk
import customtkinter as ctk
from PIL import Image
from typing import Callable, Optional
import config
from services.authentication_service import AuthenticationService
from models.user import User


class LoginView(ctk.CTkFrame):
    """
    Tela de autenticação e configuração inicial do sistema.
    Detecta automaticamente o primeiro uso para guiar o cadastro do administrador.
    """

    def __init__(self, master, auth_service: AuthenticationService, on_login_success: Callable[[User], None]):
        super().__init__(master, fg_color="transparent")
        self.auth_service = auth_service
        self.on_login_success = on_login_success

        self.is_first_run = (self.auth_service.count_users() == 0)

        self._build_ui()

    def _build_ui(self):
        # Container centralizado
        self.center_card = ctk.CTkFrame(
            self,
            width=460,
            corner_radius=16,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.center_card.place(relx=0.5, rely=0.5, anchor="center")

        if self.is_first_run:
            self._build_initial_admin_ui()
        else:
            self._build_login_ui()

    def _build_login_ui(self, prefill_saved: bool = True):
        # Limpa widgets do card
        for widget in self.center_card.winfo_children():
            widget.destroy()

        # Ícone e Cabeçalho
        self._login_ctk_image = None
        if os.path.isfile(config.ICON_PNG_PATH):
            try:
                pil_icon = Image.open(config.ICON_PNG_PATH)
                self._login_ctk_image = ctk.CTkImage(
                    light_image=pil_icon,
                    dark_image=pil_icon,
                    size=(58, 58),
                )
            except Exception:
                self._login_ctk_image = None

        if self._login_ctk_image is not None:
            self.lbl_icon = ctk.CTkLabel(
                self.center_card,
                text="",
                image=self._login_ctk_image,
            )
        else:
            self.lbl_icon = ctk.CTkLabel(
                self.center_card,
                text="📓",
                font=ctk.CTkFont(size=48),
            )
        self.lbl_icon.pack(pady=(25, 5))

        self.lbl_app_name = ctk.CTkLabel(
            self.center_card,
            text=config.APP_NAME,
            font=ctk.CTkFont(size=20, weight="bold"),
            text_color=config.COLORS["text_dark"],
            justify="center",
        )
        self.lbl_app_name.pack(fill="x", padx=45, pady=(4, 4))

        self.lbl_subtitle = ctk.CTkLabel(
            self.center_card,
            text="Entre com suas credenciais para acessar o diário",
            font=ctk.CTkFont(size=13),
            text_color=config.COLORS["text_muted"],
            justify="center",
        )
        self.lbl_subtitle.pack(fill="x", padx=45, pady=(0, 22))

        # Campo Usuário
        self.lbl_user = ctk.CTkLabel(
            self.center_card,
            text="Usuário:",
            font=ctk.CTkFont(size=13, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        )
        self.lbl_user.pack(fill="x", padx=40, pady=(0, 4))

        self.entry_username = ctk.CTkEntry(
            self.center_card,
            width=380,
            height=42,
            placeholder_text="Digite seu usuário...",
            font=ctk.CTkFont(size=14),
            corner_radius=8,
        )
        self.entry_username.pack(fill="x", padx=40, pady=(0, 14))
        self.entry_username.bind("<Return>", lambda e: self.entry_password.focus_set())

        # Campo Senha
        self.lbl_pass = ctk.CTkLabel(
            self.center_card,
            text="Senha:",
            font=ctk.CTkFont(size=13, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        )
        self.lbl_pass.pack(fill="x", padx=40, pady=(0, 4))

        self.pass_container = ctk.CTkFrame(self.center_card, fg_color="transparent")
        self.pass_container.pack(fill="x", padx=40, pady=(0, 5))

        self.entry_password = ctk.CTkEntry(
            self.pass_container,
            height=42,
            placeholder_text="Digite sua senha...",
            show="•",
            font=ctk.CTkFont(size=14),
            corner_radius=8,
        )
        self.entry_password.pack(side="left", fill="x", expand=True)
        self.entry_password.bind("<Return>", lambda e: self._handle_login())

        self.show_pass_var = False
        self.btn_toggle_pass = ctk.CTkButton(
            self.pass_container,
            text="Ver",
            width=64,
            height=42,
            corner_radius=8,
            font=ctk.CTkFont(size=12, weight="bold"),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["primary"],
            text_color=config.COLORS["button_text"],
            command=self._toggle_show_password,
        )
        self.btn_toggle_pass.pack(side="right", padx=(8, 0))

        # Flag opcional para salvar usuário e senha na tela de login
        self.remember_credentials_var = tk.BooleanVar(value=False)
        self.chk_remember_login = ctk.CTkCheckBox(
            self.center_card,
            text="Salvar usuário e senha",
            variable=self.remember_credentials_var,
            font=ctk.CTkFont(size=12),
            text_color=config.COLORS["text_muted"],
            checkbox_width=20,
            checkbox_height=20,
            corner_radius=5,
            border_width=2,
            fg_color=config.COLORS["primary"],
            hover_color=config.COLORS["primary_hover"],
            command=self._on_remember_toggled,
        )
        self.chk_remember_login.pack(anchor="w", padx=40, pady=(10, 4))

        # Mensagem de Erro
        self.lbl_error = ctk.CTkLabel(
            self.center_card,
            text="",
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["danger"],
            wraplength=380,
        )
        self.lbl_error.pack(padx=40, pady=4)

        # Botão de Login
        self.btn_login = ctk.CTkButton(
            self.center_card,
            text="Entrar no Sistema",
            width=380,
            height=44,
            font=ctk.CTkFont(size=14, weight="bold"),
            fg_color=config.COLORS["primary"],
            hover_color=config.COLORS["primary_hover"],
            text_color="#FFFFFF",
            corner_radius=8,
            command=self._handle_login,
        )
        self.btn_login.pack(fill="x", padx=40, pady=(10, 8))

        # Divisor sutil
        sep_frame = ctk.CTkFrame(self.center_card, height=1, fg_color=config.COLORS["border_dark"])
        sep_frame.pack(fill="x", padx=40, pady=(8, 12))

        # Botão para Novo Cadastro de Usuário
        self.btn_register = ctk.CTkButton(
            self.center_card,
            text="➕ Criar Novo Cadastro de Usuário",
            width=380,
            height=38,
            font=ctk.CTkFont(size=13, weight="bold"),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["success"],
            text_color=config.COLORS["button_text"],
            corner_radius=8,
            command=self._build_register_ui,
        )
        self.btn_register.pack(fill="x", padx=40, pady=(0, 24))

        # Preenche usuário e senha salvos SOMENTE quando a flag estiver marcada
        if prefill_saved:
            remember, saved_user, saved_pass = self.auth_service.get_saved_login_credentials()
            if remember and saved_user and saved_pass:
                self.entry_username.delete(0, "end")
                self.entry_username.insert(0, saved_user)
                self.entry_password.delete(0, "end")
                self.entry_password.insert(0, saved_pass)
                self.remember_credentials_var.set(True)
                self.entry_password.focus_set()
            else:
                self.remember_credentials_var.set(False)
                self.entry_username.focus_set()
        else:
            self.remember_credentials_var.set(False)
            self.entry_username.focus_set()

    def _build_initial_admin_ui(self):
        for widget in self.center_card.winfo_children():
            widget.destroy()

        self.lbl_icon = ctk.CTkLabel(self.center_card, text="🛡️", font=ctk.CTkFont(size=44))
        self.lbl_icon.pack(pady=(20, 5))

        self.lbl_title = ctk.CTkLabel(
            self.center_card,
            text="Configuração Inicial",
            font=ctk.CTkFont(size=20, weight="bold"),
            text_color=config.COLORS["text_dark"],
        )
        self.lbl_title.pack(fill="x", padx=45, pady=(0, 2))

        self.lbl_desc = ctk.CTkLabel(
            self.center_card,
            text="Bem-vindo! Crie o primeiro usuário Administrador para começar.",
            font=ctk.CTkFont(size=12),
            text_color=config.COLORS["text_muted"],
            wraplength=380,
        )
        self.lbl_desc.pack(fill="x", padx=45, pady=(0, 15))

        # Nome Completo
        self.entry_admin_fullname = ctk.CTkEntry(
            self.center_card, width=380, height=40, placeholder_text="Nome Completo (ex: João Silva)", corner_radius=8
        )
        self.entry_admin_fullname.pack(fill="x", padx=40, pady=(0, 10))

        # Usuário
        self.entry_admin_user = ctk.CTkEntry(
            self.center_card, width=380, height=40, placeholder_text="Nome de Usuário (ex: admin)", corner_radius=8
        )
        self.entry_admin_user.pack(fill="x", padx=40, pady=(0, 10))

        # Senha
        self.entry_admin_pass = ctk.CTkEntry(
            self.center_card, width=380, height=40, placeholder_text="Senha (mínimo 4 caracteres)", show="•", corner_radius=8
        )
        self.entry_admin_pass.pack(fill="x", padx=40, pady=(0, 10))

        # Confirmação de Senha
        self.entry_admin_pass_confirm = ctk.CTkEntry(
            self.center_card, width=380, height=40, placeholder_text="Confirme a Senha", show="•", corner_radius=8
        )
        self.entry_admin_pass_confirm.pack(fill="x", padx=40, pady=(0, 5))
        self.entry_admin_pass_confirm.bind("<Return>", lambda e: self._handle_create_admin())

        self.lbl_error = ctk.CTkLabel(
            self.center_card, text="", font=ctk.CTkFont(size=12, weight="bold"), text_color=config.COLORS["danger"], wraplength=380
        )
        self.lbl_error.pack(padx=40, pady=4)

        self.btn_create_admin = ctk.CTkButton(
            self.center_card,
            text="Criar Administrador e Iniciar",
            width=380,
            height=44,
            font=ctk.CTkFont(size=14, weight="bold"),
            fg_color=config.COLORS["secondary"],
            hover_color=config.COLORS["secondary_hover"],
            text_color="#FFFFFF",
            corner_radius=8,
            command=self._handle_create_admin,
        )
        self.btn_create_admin.pack(fill="x", padx=40, pady=(10, 28))

        self.entry_admin_fullname.focus_set()

    def _toggle_show_password(self):
        self.show_pass_var = not self.show_pass_var
        if self.show_pass_var:
            self.entry_password.configure(show="")
            self.btn_toggle_pass.configure(text="Ocultar")
        else:
            self.entry_password.configure(show="•")
            self.btn_toggle_pass.configure(text="Ver")

    def _on_remember_toggled(self):
        """Ao desmarcar a flag na tela de login, remove imediatamente os dados salvos."""
        if not self.remember_credentials_var.get():
            self.auth_service.clear_saved_login_credentials()

    def _handle_login(self):
        username = self.entry_username.get().strip()
        password = self.entry_password.get()

        user, msg = self.auth_service.authenticate(username, password)
        if not user:
            self.lbl_error.configure(text=msg, text_color=config.COLORS["danger"])
            return

        if self.remember_credentials_var.get():
            self.auth_service.save_login_credentials(user.username, password)
        else:
            self.auth_service.clear_saved_login_credentials()

        self.lbl_error.configure(text="")
        self.on_login_success(user)

    def _handle_create_admin(self):
        full_name = self.entry_admin_fullname.get().strip()
        username = self.entry_admin_user.get().strip()
        pwd = self.entry_admin_pass.get()
        pwd_confirm = self.entry_admin_pass_confirm.get()

        if pwd != pwd_confirm:
            self.lbl_error.configure(text="As senhas digitadas não coincidem.")
            return

        user, msg = self.auth_service.create_initial_admin(username, full_name, pwd)
        if not user:
            self.lbl_error.configure(text=msg)
            return

        self.lbl_error.configure(text="")
        self.on_login_success(user)

    def _build_register_ui(self):
        """Constrói o formulário de novo cadastro de usuário."""
        for widget in self.center_card.winfo_children():
            widget.destroy()

        self.lbl_reg_icon = ctk.CTkLabel(self.center_card, text="👤", font=ctk.CTkFont(size=44))
        self.lbl_reg_icon.pack(pady=(20, 4))

        self.lbl_reg_title = ctk.CTkLabel(
            self.center_card,
            text="Novo Cadastro de Usuário",
            font=ctk.CTkFont(size=19, weight="bold"),
            text_color=config.COLORS["text_dark"],
            justify="center",
        )
        self.lbl_reg_title.pack(fill="x", padx=40, pady=(0, 2))

        self.lbl_reg_sub = ctk.CTkLabel(
            self.center_card,
            text="Preencha os dados abaixo para criar sua conta no DailyNotes",
            font=ctk.CTkFont(size=12),
            text_color=config.COLORS["text_muted"],
            justify="center",
        )
        self.lbl_reg_sub.pack(fill="x", padx=40, pady=(0, 14))

        # Nome Completo
        self.entry_reg_fullname = ctk.CTkEntry(
            self.center_card, width=380, height=38, placeholder_text="Nome Completo (ex: Maria Souza)", corner_radius=8
        )
        self.entry_reg_fullname.pack(fill="x", padx=40, pady=(0, 8))

        # Nome de Usuário (login)
        self.entry_reg_user = ctk.CTkEntry(
            self.center_card, width=380, height=38, placeholder_text="Nome de Usuário para Login (ex: maria)", corner_radius=8
        )
        self.entry_reg_user.pack(fill="x", padx=40, pady=(0, 8))

        # Senha
        self.entry_reg_pass = ctk.CTkEntry(
            self.center_card, width=380, height=38, placeholder_text="Senha (mínimo 4 caracteres)", show="•", corner_radius=8
        )
        self.entry_reg_pass.pack(fill="x", padx=40, pady=(0, 8))

        # Confirmação de Senha
        self.entry_reg_confirm = ctk.CTkEntry(
            self.center_card, width=380, height=38, placeholder_text="Confirme sua Senha", show="•", corner_radius=8
        )
        self.entry_reg_confirm.pack(fill="x", padx=40, pady=(0, 4))
        self.entry_reg_confirm.bind("<Return>", lambda e: self._handle_register_user())

        # Mensagem de Erro ou Sucesso
        self.lbl_error = ctk.CTkLabel(
            self.center_card, text="", font=ctk.CTkFont(size=12, weight="bold"), text_color=config.COLORS["danger"], wraplength=380
        )
        self.lbl_error.pack(padx=40, pady=4)

        # Botão Salvar Novo Cadastro
        self.btn_save_register = ctk.CTkButton(
            self.center_card,
            text="💾 Salvar Novo Cadastro",
            width=380,
            height=42,
            font=ctk.CTkFont(size=14, weight="bold"),
            fg_color=config.COLORS["success"],
            hover_color=config.COLORS["success_hover"],
            text_color="#FFFFFF",
            corner_radius=8,
            command=self._handle_register_user,
        )
        self.btn_save_register.pack(fill="x", padx=40, pady=(6, 8))

        # Botão Voltar para Login
        self.btn_back_login = ctk.CTkButton(
            self.center_card,
            text="↩️ Voltar para o Login",
            width=380,
            height=36,
            font=ctk.CTkFont(size=12),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["border_dark"],
            text_color=config.COLORS["button_text"],
            corner_radius=8,
            command=self._build_login_ui,
        )
        self.btn_back_login.pack(fill="x", padx=40, pady=(0, 22))

        self.entry_reg_fullname.focus_set()

    def _handle_register_user(self):
        full_name = self.entry_reg_fullname.get().strip()
        username = self.entry_reg_user.get().strip()
        pwd = self.entry_reg_pass.get()
        pwd_confirm = self.entry_reg_confirm.get()

        if not full_name:
            self.lbl_error.configure(text="Informe seu nome completo.", text_color=config.COLORS["danger"])
            return

        if not username:
            self.lbl_error.configure(text="Informe um nome de usuário para login.", text_color=config.COLORS["danger"])
            return

        if pwd != pwd_confirm:
            self.lbl_error.configure(text="As senhas digitadas não coincidem.", text_color=config.COLORS["danger"])
            return

        user, msg = self.auth_service.register_user(username, full_name, pwd)
        if not user:
            self.lbl_error.configure(text=msg, text_color=config.COLORS["danger"])
            return

        # Cadastro realizado com sucesso: retorna à tela de login já com o usuário preenchido
        self._build_login_ui(prefill_saved=False)
        self.entry_username.delete(0, "end")
        self.entry_username.insert(0, username)
        self.entry_password.focus_set()
        self.lbl_error.configure(
            text="✅ Usuário cadastrado com sucesso! Digite sua senha para entrar.",
            text_color=config.COLORS["success"],
        )
