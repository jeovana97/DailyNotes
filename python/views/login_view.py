import os
import tkinter as tk
import customtkinter as ctk
from PIL import Image
from typing import Callable, Optional
import config
from services.authentication_service import AuthenticationService
from models.user import User
from utils.input_masks import attach_cpf_mask
from utils.validators import normalize_cpf, validate_cpf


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

        self.lbl_dev_badge = None
        if config.is_dev_mode():
            self.lbl_dev_badge = ctk.CTkLabel(
                self.center_card,
                text=f"🧪 {config.DEV_ENV_LABEL}",
                font=ctk.CTkFont(size=11, weight="bold"),
                fg_color=config.COLORS["warning"],
                text_color="#FFFFFF",
                corner_radius=6,
                padx=10,
                pady=2,
            )
            self.lbl_dev_badge.pack(pady=(0, 6))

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

        # Linha de opções: Salvar credenciais (esq.) + Esqueci minha senha (dir.)
        options_row = ctk.CTkFrame(self.center_card, fg_color="transparent")
        options_row.pack(fill="x", padx=40, pady=(10, 4))

        self.remember_credentials_var = tk.BooleanVar(value=False)
        self.chk_remember_login = ctk.CTkCheckBox(
            options_row,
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
        self.chk_remember_login.pack(side="left")

        self.btn_forgot_password = ctk.CTkButton(
            options_row,
            text="Esqueci minha senha",
            width=142,
            height=26,
            corner_radius=6,
            font=ctk.CTkFont(size=12, weight="bold"),
            fg_color="transparent",
            hover_color=config.COLORS["card_dark_alt"],
            text_color=config.COLORS["primary"],
            command=self._open_forgot_password_flow,
        )
        self.btn_forgot_password.pack(side="right")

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
            self.center_card, width=380, height=38, placeholder_text="Nome de Usuário (ex: admin)", corner_radius=8
        )
        self.entry_admin_user.pack(fill="x", padx=40, pady=(0, 8))

        # CPF (obrigatório para o Administrador — usado para recuperação de senha)
        self.entry_admin_cpf = ctk.CTkEntry(
            self.center_card,
            width=380,
            height=38,
            placeholder_text="CPF obrigatório do Administrador (000.000.000-00)",
            corner_radius=8,
        )
        self.entry_admin_cpf.pack(fill="x", padx=40, pady=(0, 8))
        self._admin_cpf_mask = attach_cpf_mask(self.entry_admin_cpf, allow_empty=False)

        # Senha
        self.entry_admin_pass = ctk.CTkEntry(
            self.center_card, width=380, height=38, placeholder_text="Senha (mínimo 4 caracteres)", show="•", corner_radius=8
        )
        self.entry_admin_pass.pack(fill="x", padx=40, pady=(0, 8))

        # Confirmação de Senha
        self.entry_admin_pass_confirm = ctk.CTkEntry(
            self.center_card, width=380, height=38, placeholder_text="Confirme a Senha", show="•", corner_radius=8
        )
        self.entry_admin_pass_confirm.pack(fill="x", padx=40, pady=(0, 4))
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
        cpf = self.entry_admin_cpf.get().strip()
        pwd = self.entry_admin_pass.get()
        pwd_confirm = self.entry_admin_pass_confirm.get()

        ok_cpf, _digits, msg_cpf = validate_cpf(cpf)
        if not ok_cpf:
            if hasattr(self, "_admin_cpf_mask"):
                self._admin_cpf_mask.set_error_state(True)
            self.lbl_error.configure(text=msg_cpf, text_color=config.COLORS["danger"])
            self.entry_admin_cpf.focus_set()
            return

        if pwd != pwd_confirm:
            self.lbl_error.configure(text="As senhas digitadas não coincidem.", text_color=config.COLORS["danger"])
            return

        user, msg = self.auth_service.create_initial_admin(
            username, full_name, pwd, cpf=cpf, require_cpf=True
        )
        if not user:
            self.lbl_error.configure(text=msg, text_color=config.COLORS["danger"])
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
            text=f"Preencha os dados abaixo para criar sua conta no {config.APP_NAME}",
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

        # CPF (opcional para usuários comuns — se informado, habilita recuperação de senha por CPF)
        self.entry_reg_cpf = ctk.CTkEntry(
            self.center_card,
            width=380,
            height=38,
            placeholder_text="CPF opcional (000.000.000-00)",
            corner_radius=8,
        )
        self.entry_reg_cpf.pack(fill="x", padx=40, pady=(0, 8))
        self._reg_cpf_mask = attach_cpf_mask(self.entry_reg_cpf, allow_empty=True)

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
        cpf = self.entry_reg_cpf.get().strip()
        pwd = self.entry_reg_pass.get()
        pwd_confirm = self.entry_reg_confirm.get()

        if not full_name:
            self.lbl_error.configure(text="Informe seu nome completo.", text_color=config.COLORS["danger"])
            return

        if not username:
            self.lbl_error.configure(text="Informe um nome de usuário para login.", text_color=config.COLORS["danger"])
            return

        if cpf:
            ok_cpf, _digits, msg_cpf = validate_cpf(cpf)
            if not ok_cpf:
                if hasattr(self, "_reg_cpf_mask"):
                    self._reg_cpf_mask.set_error_state(True)
                self.lbl_error.configure(text=msg_cpf, text_color=config.COLORS["danger"])
                self.entry_reg_cpf.focus_set()
                return
        elif hasattr(self, "_reg_cpf_mask"):
            self._reg_cpf_mask.set_error_state(False)

        if pwd != pwd_confirm:
            self.lbl_error.configure(text="As senhas digitadas não coincidem.", text_color=config.COLORS["danger"])
            return

        user, msg = self.auth_service.register_user(username, full_name, pwd, cpf=cpf)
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

    # =========================================================================
    # Fluxo "Esqueci minha senha" (Validação por CPF -> Nova Senha)
    # =========================================================================

    def _open_forgot_password_flow(self):
        prefill_user = ""
        try:
            if hasattr(self, "entry_username") and self.entry_username.winfo_exists():
                prefill_user = self.entry_username.get().strip()
        except Exception:
            prefill_user = ""
        self._build_forgot_password_ui(prefill_username=prefill_user)

    def _build_forgot_password_ui(self, prefill_username: str = ""):
        """Etapa 1 da recuperação: solicita o Usuário e verifica se há CPF cadastrado antes de pedi-lo."""
        for widget in self.center_card.winfo_children():
            widget.destroy()

        self._recovery_token: Optional[str] = None
        self._recovery_username: str = ""

        self.lbl_rec_icon = ctk.CTkLabel(self.center_card, text="🔐", font=ctk.CTkFont(size=44))
        self.lbl_rec_icon.pack(pady=(22, 4))

        self.lbl_rec_title = ctk.CTkLabel(
            self.center_card,
            text="Recuperação de Senha",
            font=ctk.CTkFont(size=19, weight="bold"),
            text_color=config.COLORS["text_dark"],
            justify="center",
        )
        self.lbl_rec_title.pack(fill="x", padx=40, pady=(0, 4))

        self.lbl_rec_sub = ctk.CTkLabel(
            self.center_card,
            text="Informe seu nome de usuário para verificar a recuperação de senha da sua conta.",
            font=ctk.CTkFont(size=12),
            text_color=config.COLORS["text_muted"],
            wraplength=380,
            justify="center",
        )
        self.lbl_rec_sub.pack(fill="x", padx=40, pady=(0, 16))

        # Campo Usuário
        ctk.CTkLabel(
            self.center_card,
            text="Usuário:",
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        ).pack(fill="x", padx=40, pady=(0, 4))

        self.entry_rec_user = ctk.CTkEntry(
            self.center_card,
            width=380,
            height=40,
            placeholder_text="Digite seu nome de usuário...",
            font=ctk.CTkFont(size=14),
            corner_radius=8,
        )
        self.entry_rec_user.pack(fill="x", padx=40, pady=(0, 8))
        if prefill_username:
            self.entry_rec_user.insert(0, prefill_username)
        self.entry_rec_user.bind("<Return>", lambda _e: self._handle_check_recovery_user())

        # Mensagem de feedback
        self.lbl_error = ctk.CTkLabel(
            self.center_card,
            text="",
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["danger"],
            wraplength=380,
            justify="center",
        )
        self.lbl_error.pack(padx=40, pady=6)

        # Botão Continuar
        self.btn_rec_continue = ctk.CTkButton(
            self.center_card,
            text="Continuar",
            width=380,
            height=42,
            font=ctk.CTkFont(size=14, weight="bold"),
            fg_color=config.COLORS["primary"],
            hover_color=config.COLORS["primary_hover"],
            text_color="#FFFFFF",
            corner_radius=8,
            command=self._handle_check_recovery_user,
        )
        self.btn_rec_continue.pack(fill="x", padx=40, pady=(6, 8))

        # Botão Voltar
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
            command=lambda: self._build_login_ui(prefill_saved=False),
        )
        self.btn_back_login.pack(fill="x", padx=40, pady=(0, 24))

        self.entry_rec_user.focus_set()

    def _handle_check_recovery_user(self):
        username = self.entry_rec_user.get().strip()
        if not username:
            self.lbl_error.configure(text="Informe o nome de usuário.", text_color=config.COLORS["danger"])
            self.entry_rec_user.focus_set()
            return

        mode, msg = self.auth_service.check_password_recovery_requirement(username)
        if mode in ("invalid", "locked"):
            self.lbl_error.configure(text=msg, text_color=config.COLORS["danger"])
            self.entry_rec_user.focus_set()
            return

        if mode == "admin_reset_required":
            # Não solicita CPF para usuário comum sem CPF cadastrado; orienta redefinição pelo Administrador
            self.lbl_error.configure(text=msg, text_color=config.COLORS["warning"])
            return

        self._build_recovery_cpf_step_ui(username=username)

    def _build_recovery_cpf_step_ui(self, username: str):
        """Etapa 2 da recuperação: solicita e valida o CPF cadastrado para a conta."""
        for widget in self.center_card.winfo_children():
            widget.destroy()

        self._recovery_token = None
        self._recovery_username = username

        self.lbl_rec_icon = ctk.CTkLabel(self.center_card, text="🔐", font=ctk.CTkFont(size=44))
        self.lbl_rec_icon.pack(pady=(22, 4))

        self.lbl_rec_title = ctk.CTkLabel(
            self.center_card,
            text="Validar CPF Cadastrado",
            font=ctk.CTkFont(size=19, weight="bold"),
            text_color=config.COLORS["text_dark"],
            justify="center",
        )
        self.lbl_rec_title.pack(fill="x", padx=40, pady=(0, 4))

        self.lbl_rec_sub = ctk.CTkLabel(
            self.center_card,
            text=(
                f"Conta selecionada: @{username}\n"
                "Informe o CPF cadastrado para validar sua identidade e cadastrar uma nova senha."
            ),
            font=ctk.CTkFont(size=12),
            text_color=config.COLORS["text_muted"],
            wraplength=380,
            justify="center",
        )
        self.lbl_rec_sub.pack(fill="x", padx=40, pady=(0, 14))

        # Campo CPF com máscara 000.000.000-00
        ctk.CTkLabel(
            self.center_card,
            text="CPF cadastrado:",
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        ).pack(fill="x", padx=40, pady=(0, 4))

        self.entry_rec_cpf = ctk.CTkEntry(
            self.center_card,
            width=380,
            height=40,
            placeholder_text="000.000.000-00",
            font=ctk.CTkFont(size=14),
            corner_radius=8,
        )
        self.entry_rec_cpf.pack(fill="x", padx=40, pady=(0, 6))
        self._rec_cpf_mask = attach_cpf_mask(self.entry_rec_cpf, allow_empty=False)
        self.entry_rec_cpf.bind("<Return>", lambda _e: self._handle_verify_recovery_identity())

        # Mensagem de feedback
        self.lbl_error = ctk.CTkLabel(
            self.center_card,
            text="",
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["danger"],
            wraplength=380,
            justify="center",
        )
        self.lbl_error.pack(padx=40, pady=6)

        # Botão Validar
        self.btn_rec_validate = ctk.CTkButton(
            self.center_card,
            text="Validar Dados e Continuar",
            width=380,
            height=42,
            font=ctk.CTkFont(size=14, weight="bold"),
            fg_color=config.COLORS["primary"],
            hover_color=config.COLORS["primary_hover"],
            text_color="#FFFFFF",
            corner_radius=8,
            command=self._handle_verify_recovery_identity,
        )
        self.btn_rec_validate.pack(fill="x", padx=40, pady=(6, 8))

        # Botão Alterar Usuário
        self.btn_change_rec_user = ctk.CTkButton(
            self.center_card,
            text="↩️ Informar Outro Usuário",
            width=380,
            height=34,
            font=ctk.CTkFont(size=12),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["border_dark"],
            text_color=config.COLORS["button_text"],
            corner_radius=8,
            command=lambda u=username: self._build_forgot_password_ui(prefill_username=u),
        )
        self.btn_change_rec_user.pack(fill="x", padx=40, pady=(0, 6))

        # Botão Voltar ao Login
        self.btn_back_login = ctk.CTkButton(
            self.center_card,
            text="Voltar para o Login",
            width=380,
            height=32,
            font=ctk.CTkFont(size=12),
            fg_color="transparent",
            hover_color=config.COLORS["card_dark_alt"],
            text_color=config.COLORS["text_muted"],
            corner_radius=8,
            command=lambda: self._build_login_ui(prefill_saved=False),
        )
        self.btn_back_login.pack(fill="x", padx=40, pady=(0, 20))

        self.entry_rec_cpf.focus_set()

    def _handle_verify_recovery_identity(self):
        username = (self._recovery_username or "").strip()
        if not username and hasattr(self, "entry_rec_user"):
            try:
                if self.entry_rec_user.winfo_exists():
                    username = self.entry_rec_user.get().strip()
            except Exception:
                username = ""
        cpf = self.entry_rec_cpf.get().strip()

        if not username:
            self.lbl_error.configure(text="Informe o nome de usuário.", text_color=config.COLORS["danger"])
            return

        is_legacy_key = (normalize_cpf(cpf) == AuthenticationService.LEGACY_NO_CPF_RECOVERY_KEY)
        if not is_legacy_key:
            ok_cpf, _digits, msg_cpf = validate_cpf(cpf)
            if not ok_cpf:
                if hasattr(self, "_rec_cpf_mask"):
                    self._rec_cpf_mask.set_error_state(True)
                self.lbl_error.configure(text=msg_cpf, text_color=config.COLORS["danger"])
                self.entry_rec_cpf.focus_set()
                return

        token, msg = self.auth_service.verify_password_recovery_identity(username, cpf)
        if not token:
            self.lbl_error.configure(text=msg, text_color=config.COLORS["danger"])
            return

        if self.auth_service.recovery_token_requires_cpf(token):
            self._build_recovery_register_cpf_step_ui(username=username, recovery_token=token)
            return

        self._build_reset_password_step_ui(username=username, recovery_token=token)

    def _build_recovery_register_cpf_step_ui(self, username: str, recovery_token: str):
        """
        Etapa intermediária obrigatória para contas sem CPF que informaram 111.111.111-11:
        exige o preenchimento e confirmação de um CPF verdadeiro antes de redefinir a senha.
        """
        for widget in self.center_card.winfo_children():
            widget.destroy()

        self._recovery_token = recovery_token
        self._recovery_username = username

        self.lbl_rec_cpf_icon = ctk.CTkLabel(self.center_card, text="🪪", font=ctk.CTkFont(size=44))
        self.lbl_rec_cpf_icon.pack(pady=(22, 4))

        self.lbl_rec_cpf_title = ctk.CTkLabel(
            self.center_card,
            text="Cadastrar CPF Obrigatório",
            font=ctk.CTkFont(size=19, weight="bold"),
            text_color=config.COLORS["text_dark"],
            justify="center",
        )
        self.lbl_rec_cpf_title.pack(fill="x", padx=40, pady=(0, 4))

        self.lbl_rec_cpf_sub = ctk.CTkLabel(
            self.center_card,
            text=(
                f"A conta @{username} ainda não possui CPF cadastrado.\n"
                "Informe e confirme seu CPF verdadeiro para prosseguir com a redefinição de senha."
            ),
            font=ctk.CTkFont(size=12),
            text_color=config.COLORS["text_muted"],
            wraplength=380,
            justify="center",
        )
        self.lbl_rec_cpf_sub.pack(fill="x", padx=40, pady=(0, 14))

        ctk.CTkLabel(
            self.center_card,
            text="Seu CPF verdadeiro:",
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        ).pack(fill="x", padx=40, pady=(0, 4))

        self.entry_rec_new_cpf = ctk.CTkEntry(
            self.center_card,
            width=380,
            height=40,
            placeholder_text="000.000.000-00",
            font=ctk.CTkFont(size=14),
            corner_radius=8,
        )
        self.entry_rec_new_cpf.pack(fill="x", padx=40, pady=(0, 10))
        self._rec_new_cpf_mask = attach_cpf_mask(self.entry_rec_new_cpf, allow_empty=False)
        self.entry_rec_new_cpf.bind("<Return>", lambda _e: self.entry_rec_confirm_cpf.focus_set())

        ctk.CTkLabel(
            self.center_card,
            text="Confirmar CPF:",
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        ).pack(fill="x", padx=40, pady=(0, 4))

        self.entry_rec_confirm_cpf = ctk.CTkEntry(
            self.center_card,
            width=380,
            height=40,
            placeholder_text="Repita seu CPF (000.000.000-00)",
            font=ctk.CTkFont(size=14),
            corner_radius=8,
        )
        self.entry_rec_confirm_cpf.pack(fill="x", padx=40, pady=(0, 6))
        self._rec_confirm_cpf_mask = attach_cpf_mask(self.entry_rec_confirm_cpf, allow_empty=False)
        self.entry_rec_confirm_cpf.bind("<Return>", lambda _e: self._handle_bind_cpf_in_recovery())

        self.lbl_error = ctk.CTkLabel(
            self.center_card,
            text="",
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["danger"],
            wraplength=380,
            justify="center",
        )
        self.lbl_error.pack(padx=40, pady=6)

        self.btn_rec_bind_cpf = ctk.CTkButton(
            self.center_card,
            text="Validar CPF e Continuar",
            width=380,
            height=42,
            font=ctk.CTkFont(size=14, weight="bold"),
            fg_color=config.COLORS["primary"],
            hover_color=config.COLORS["primary_hover"],
            text_color="#FFFFFF",
            corner_radius=8,
            command=self._handle_bind_cpf_in_recovery,
        )
        self.btn_rec_bind_cpf.pack(fill="x", padx=40, pady=(6, 8))

        self.btn_cancel_rec_cpf = ctk.CTkButton(
            self.center_card,
            text="↩️ Cancelar e Voltar ao Login",
            width=380,
            height=36,
            font=ctk.CTkFont(size=12),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["border_dark"],
            text_color=config.COLORS["button_text"],
            corner_radius=8,
            command=lambda: self._build_login_ui(prefill_saved=False),
        )
        self.btn_cancel_rec_cpf.pack(fill="x", padx=40, pady=(0, 24))

        self.entry_rec_new_cpf.focus_set()

    def _handle_bind_cpf_in_recovery(self):
        new_cpf = self.entry_rec_new_cpf.get().strip()
        confirm_cpf = self.entry_rec_confirm_cpf.get().strip()

        ok_cpf, digits, msg_cpf = validate_cpf(new_cpf)
        if not ok_cpf:
            if hasattr(self, "_rec_new_cpf_mask"):
                self._rec_new_cpf_mask.set_error_state(True)
            self.lbl_error.configure(text=msg_cpf, text_color=config.COLORS["danger"])
            self.entry_rec_new_cpf.focus_set()
            return

        if normalize_cpf(confirm_cpf) != digits:
            if hasattr(self, "_rec_confirm_cpf_mask"):
                self._rec_confirm_cpf_mask.set_error_state(True)
            self.lbl_error.configure(
                text="Os CPFs informados não coincidem. Verifique os dígitos.",
                text_color=config.COLORS["danger"],
            )
            self.entry_rec_confirm_cpf.focus_set()
            return

        ok, msg = self.auth_service.bind_cpf_in_password_recovery(
            self._recovery_token or "",
            digits,
        )
        if not ok:
            self.lbl_error.configure(text=msg, text_color=config.COLORS["danger"])
            return

        self._build_reset_password_step_ui(
            username=self._recovery_username,
            recovery_token=self._recovery_token or "",
            cpf_just_bound=True,
        )

    def _build_reset_password_step_ui(
        self,
        username: str,
        recovery_token: str,
        cpf_just_bound: bool = False,
    ):
        """Etapa final da recuperação: permite cadastrar a nova senha sem exibir a senha antiga."""
        for widget in self.center_card.winfo_children():
            widget.destroy()

        self._recovery_token = recovery_token
        self._recovery_username = username
        self._recovery_cpf_just_bound = cpf_just_bound

        self.lbl_rst_icon = ctk.CTkLabel(self.center_card, text="🔑", font=ctk.CTkFont(size=44))
        self.lbl_rst_icon.pack(pady=(22, 4))

        self.lbl_rst_title = ctk.CTkLabel(
            self.center_card,
            text="Cadastrar Nova Senha",
            font=ctk.CTkFont(size=19, weight="bold"),
            text_color=config.COLORS["text_dark"],
            justify="center",
        )
        self.lbl_rst_title.pack(fill="x", padx=40, pady=(0, 4))

        sub_msg = (
            f"✅ CPF validado para @{username}! Agora defina uma nova senha abaixo:"
            if cpf_just_bound
            else f"✅ Dados validados para @{username}. Defina uma nova senha abaixo:"
        )
        self.lbl_rst_sub = ctk.CTkLabel(
            self.center_card,
            text=sub_msg,
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["success"],
            wraplength=380,
            justify="center",
        )
        self.lbl_rst_sub.pack(fill="x", padx=40, pady=(0, 14))

        # Nova Senha + botão Ver/Ocultar
        ctk.CTkLabel(
            self.center_card,
            text="Nova Senha:",
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        ).pack(fill="x", padx=40, pady=(0, 4))

        new_pass_row = ctk.CTkFrame(self.center_card, fg_color="transparent")
        new_pass_row.pack(fill="x", padx=40, pady=(0, 10))

        self.entry_rec_new_pass = ctk.CTkEntry(
            new_pass_row,
            height=40,
            placeholder_text="Nova senha (mínimo 4 caracteres)",
            show="•",
            font=ctk.CTkFont(size=14),
            corner_radius=8,
        )
        self.entry_rec_new_pass.pack(side="left", fill="x", expand=True)
        self.entry_rec_new_pass.bind("<Return>", lambda _e: self.entry_rec_confirm_pass.focus_set())

        self._show_rec_pass = False
        self.btn_toggle_rec_pass = ctk.CTkButton(
            new_pass_row,
            text="Ver",
            width=64,
            height=40,
            corner_radius=8,
            font=ctk.CTkFont(size=12, weight="bold"),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["primary"],
            text_color=config.COLORS["button_text"],
            command=self._toggle_show_recovery_password,
        )
        self.btn_toggle_rec_pass.pack(side="right", padx=(8, 0))

        # Confirmação da Nova Senha
        ctk.CTkLabel(
            self.center_card,
            text="Confirmar Nova Senha:",
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        ).pack(fill="x", padx=40, pady=(0, 4))

        self.entry_rec_confirm_pass = ctk.CTkEntry(
            self.center_card,
            width=380,
            height=40,
            placeholder_text="Repita a nova senha",
            show="•",
            font=ctk.CTkFont(size=14),
            corner_radius=8,
        )
        self.entry_rec_confirm_pass.pack(fill="x", padx=40, pady=(0, 6))
        self.entry_rec_confirm_pass.bind("<Return>", lambda _e: self._handle_complete_password_recovery())

        self.lbl_error = ctk.CTkLabel(
            self.center_card,
            text="",
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["danger"],
            wraplength=380,
            justify="center",
        )
        self.lbl_error.pack(padx=40, pady=6)

        self.btn_rec_save = ctk.CTkButton(
            self.center_card,
            text="💾 Salvar Nova Senha",
            width=380,
            height=42,
            font=ctk.CTkFont(size=14, weight="bold"),
            fg_color=config.COLORS["success"],
            hover_color=config.COLORS["success_hover"],
            text_color="#FFFFFF",
            corner_radius=8,
            command=self._handle_complete_password_recovery,
        )
        self.btn_rec_save.pack(fill="x", padx=40, pady=(6, 8))

        self.btn_cancel_rec = ctk.CTkButton(
            self.center_card,
            text="↩️ Cancelar e Voltar ao Login",
            width=380,
            height=36,
            font=ctk.CTkFont(size=12),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["border_dark"],
            text_color=config.COLORS["button_text"],
            corner_radius=8,
            command=lambda: self._build_login_ui(prefill_saved=False),
        )
        self.btn_cancel_rec.pack(fill="x", padx=40, pady=(0, 24))

        self.entry_rec_new_pass.focus_set()

    def _toggle_show_recovery_password(self):
        self._show_rec_pass = not self._show_rec_pass
        show_ch = "" if self._show_rec_pass else "•"
        self.entry_rec_new_pass.configure(show=show_ch)
        self.entry_rec_confirm_pass.configure(show=show_ch)
        self.btn_toggle_rec_pass.configure(text="Ocultar" if self._show_rec_pass else "Ver")

    def _handle_complete_password_recovery(self):
        new_pwd = self.entry_rec_new_pass.get()
        confirm_pwd = self.entry_rec_confirm_pass.get()

        if new_pwd != confirm_pwd:
            self.lbl_error.configure(
                text="As senhas digitadas não coincidem.",
                text_color=config.COLORS["danger"],
            )
            self.entry_rec_confirm_pass.focus_set()
            return

        ok, msg = self.auth_service.complete_password_recovery(
            self._recovery_token or "",
            new_pwd,
        )
        if not ok:
            self.lbl_error.configure(text=msg, text_color=config.COLORS["danger"])
            return

        target_user = self._recovery_username
        cpf_just_bound = bool(getattr(self, "_recovery_cpf_just_bound", False))
        self._recovery_token = None
        self._recovery_username = ""
        self._recovery_cpf_just_bound = False

        # Retorna à tela de login com o usuário preenchido e senha limpa
        self._build_login_ui(prefill_saved=False)
        self.entry_username.delete(0, "end")
        self.entry_username.insert(0, target_user)
        self.entry_password.delete(0, "end")
        self.entry_password.focus_set()
        success_msg = (
            "✅ CPF cadastrado e senha redefinida com sucesso! Digite sua nova senha para entrar."
            if cpf_just_bound
            else "✅ Senha redefinida com sucesso! Digite sua nova senha para entrar."
        )
        self.lbl_error.configure(
            text=success_msg,
            text_color=config.COLORS["success"],
        )
