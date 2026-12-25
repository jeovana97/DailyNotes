import tkinter as tk
from typing import Optional, Callable, List
import customtkinter as ctk

import config
from database.connection import get_data_fingerprint
from models.user import User
from services.authentication_service import AuthenticationService
from views.components.dialogs import show_message, ask_confirmation
from utils.input_masks import attach_cpf_mask
from utils.validators import validate_cpf
from utils.window_utils import center_modal_on_parent


class UserModalDialog(ctk.CTkToplevel):
    """Modal para cadastro ou edição de usuário."""
    def __init__(self, parent, title: str, user: Optional[User] = None):
        super().__init__(parent)
        self.title(title)
        
        # Dimensões adequadas para acomodar todos os campos e a barra de botões
        win_w = 480
        win_h = 630 if user is None else 575
        self.geometry(f"{win_w}x{win_h}")
        self.minsize(440, 460)
        self.resizable(True, True)
        self.transient(parent)
        self.grab_set()

        self.user = user
        self.result = None

        center_modal_on_parent(self, parent, win_w, win_h)

        # 1. Barra inferior FIXA para os botões de ação (GARANTIDA visibilidade sempre)
        self.btn_frame = ctk.CTkFrame(self, fg_color="transparent")
        self.btn_frame.pack(side="bottom", fill="x", padx=20, pady=(8, 14))

        btn_save_text = "💾 Salvar Novo Usuário" if not user else "💾 Salvar Alterações"
        self.btn_save = ctk.CTkButton(
            self.btn_frame,
            text=btn_save_text,
            width=180,
            height=38,
            corner_radius=8,
            font=ctk.CTkFont(size=13, weight="bold"),
            fg_color=config.COLORS["success"],
            hover_color=config.COLORS["success_hover"],
            text_color="#FFFFFF",
            command=self._on_save,
        )
        self.btn_save.pack(side="left")

        self.btn_cancel = ctk.CTkButton(
            self.btn_frame,
            text="Cancelar",
            width=100,
            height=38,
            corner_radius=8,
            font=ctk.CTkFont(size=13),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["border_dark"],
            text_color=config.COLORS["button_text"],
            command=self.destroy,
        )
        self.btn_cancel.pack(side="right")

        # 2. Container com rolagem para os campos do formulário (evita cortes em qualquer resolução/DPI)
        self.container = ctk.CTkScrollableFrame(
            self,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.container.pack(side="top", fill="both", expand=True, padx=15, pady=(15, 6))

        header_title = "👤 Novo Cadastro de Usuário" if not user else f"✏️ Editar Usuário: {user.username}"
        self.lbl_title = ctk.CTkLabel(
            self.container,
            text=header_title,
            font=ctk.CTkFont(size=16, weight="bold"),
            text_color=config.COLORS["text_dark"],
        )
        self.lbl_title.pack(pady=(12, 12))

        # Nome Completo
        self.lbl_name = ctk.CTkLabel(
            self.container,
            text="Nome Completo:",
            anchor="w",
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["text_dark"],
        )
        self.lbl_name.pack(fill="x", padx=25, pady=(0, 2))
        self.entry_name = ctk.CTkEntry(self.container, height=36, corner_radius=6)
        self.entry_name.pack(fill="x", padx=25, pady=(0, 10))
        self.entry_name.bind("<Return>", lambda e: self._on_save())
        if user:
            self.entry_name.insert(0, user.full_name)

        # Nome de Usuário
        self.lbl_user = ctk.CTkLabel(
            self.container,
            text="Nome de Usuário (login):",
            anchor="w",
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["text_dark"],
        )
        self.lbl_user.pack(fill="x", padx=25, pady=(0, 2))
        self.entry_username = ctk.CTkEntry(self.container, height=36, corner_radius=6)
        self.entry_username.pack(fill="x", padx=25, pady=(0, 10))
        self.entry_username.bind("<Return>", lambda e: self._on_save())
        if user:
            self.entry_username.insert(0, user.username)
            self.entry_username.configure(state="disabled")

        # CPF (obrigatório apenas para Administrador; opcional para usuários comuns)
        self.lbl_cpf = ctk.CTkLabel(
            self.container,
            text="CPF (opcional — para recuperação de senha):",
            anchor="w",
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["text_dark"],
        )
        self.lbl_cpf.pack(fill="x", padx=25, pady=(0, 2))
        self.entry_cpf = ctk.CTkEntry(
            self.container,
            height=36,
            placeholder_text="000.000.000-00 (opcional)",
            corner_radius=6,
        )
        self.entry_cpf.pack(fill="x", padx=25, pady=(0, 10))
        self._cpf_mask = attach_cpf_mask(self.entry_cpf, allow_empty=True)
        self.entry_cpf.bind("<Return>", lambda e: self._on_save())

        # Senha (apenas no cadastro)
        if not user:
            self.lbl_pass = ctk.CTkLabel(
                self.container,
                text="Senha Inicial:",
                anchor="w",
                font=ctk.CTkFont(size=12, weight="bold"),
                text_color=config.COLORS["text_dark"],
            )
            self.lbl_pass.pack(fill="x", padx=25, pady=(0, 2))
            self.entry_password = ctk.CTkEntry(self.container, height=36, show="•", corner_radius=6)
            self.entry_password.pack(fill="x", padx=25, pady=(0, 10))
            self.entry_password.bind("<Return>", lambda e: self._on_save())

        # Perfil (Admin vs Usuário comum)
        self.lbl_role = ctk.CTkLabel(
            self.container,
            text="Perfil de Acesso:",
            anchor="w",
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["text_dark"],
        )
        self.lbl_role.pack(fill="x", padx=25, pady=(0, 2))
        self.combo_role = ctk.CTkComboBox(
            self.container,
            values=["user (Usuário Padrão)", "admin (Administrador)"],
            height=36,
            corner_radius=6,
            command=self._on_role_changed,
        )
        if user and user.is_admin:
            self.combo_role.set("admin (Administrador)")
        else:
            self.combo_role.set("user (Usuário Padrão)")
        self.combo_role.pack(fill="x", padx=25, pady=(0, 10))

        # Checkboxes de permissão
        self.var_can_view_all = tk.BooleanVar(value=user.can_view_all_diaries if user else False)
        self.chk_can_view_all = ctk.CTkCheckBox(
            self.container,
            text="Permitir consultar os diários de outros usuários",
            variable=self.var_can_view_all,
            font=ctk.CTkFont(size=12),
            text_color=config.COLORS["text_dark"],
        )
        self.chk_can_view_all.pack(anchor="w", padx=25, pady=(5, 5))

        self.var_is_active = tk.BooleanVar(value=user.is_active if user else True)
        self.chk_is_active = ctk.CTkCheckBox(
            self.container,
            text="Usuário ativo (pode fazer login)",
            variable=self.var_is_active,
            font=ctk.CTkFont(size=12),
            text_color=config.COLORS["text_dark"],
        )
        self.chk_is_active.pack(anchor="w", padx=25, pady=(5, 15))

        self._on_role_changed(self.combo_role.get())

        self.wait_window(self)

    def _on_role_changed(self, choice: str):
        is_admin = "admin" in choice.lower()
        if not is_admin:
            self.var_can_view_all.set(False)
            self.chk_can_view_all.configure(state="disabled")
        else:
            self.chk_can_view_all.configure(state="normal")
        self._update_cpf_field_for_role(is_admin)

    def _update_cpf_field_for_role(self, is_admin: bool):
        """Ajusta rótulo, placeholder e obrigatoriedade do CPF conforme o perfil selecionado."""
        if not self.user:
            if is_admin:
                cpf_label_txt = "CPF (obrigatório para Administrador):"
                cpf_placeholder = "000.000.000-00 (obrigatório)"
                cpf_color = config.COLORS["text_dark"]
                allow_empty = False
            else:
                cpf_label_txt = "CPF (opcional — para recuperação de senha):"
                cpf_placeholder = "000.000.000-00 (opcional)"
                cpf_color = config.COLORS["text_dark"]
                allow_empty = True
        elif self.user.has_cpf:
            cpf_label_txt = f"CPF (atual: {self.user.masked_cpf} — deixe em branco para manter):"
            cpf_placeholder = "Novo CPF opcional (000.000.000-00)"
            cpf_color = config.COLORS["text_dark"]
            allow_empty = True
        elif is_admin:
            cpf_label_txt = "CPF (⚠️ obrigatório para Administrador — informe para vincular):"
            cpf_placeholder = "000.000.000-00 (obrigatório)"
            cpf_color = config.COLORS["warning"]
            allow_empty = False
        else:
            cpf_label_txt = "CPF (opcional — informe se desejar vincular):"
            cpf_placeholder = "000.000.000-00 (opcional)"
            cpf_color = config.COLORS["text_dark"]
            allow_empty = True

        self.lbl_cpf.configure(text=cpf_label_txt, text_color=cpf_color)
        try:
            if not self.entry_cpf.get().strip():
                self.entry_cpf.configure(placeholder_text=cpf_placeholder)
        except Exception:
            pass
        self._cpf_mask.allow_empty = allow_empty
        if allow_empty and not self.entry_cpf.get().strip():
            self._cpf_mask.set_error_state(False)

    def _on_save(self):
        name = self.entry_name.get().strip()
        username = self.entry_username.get().strip()
        cpf = self.entry_cpf.get().strip()
        role = "admin" if "admin" in self.combo_role.get().lower() else "user"
        can_view_all = self.var_can_view_all.get()
        is_active = self.var_is_active.get()

        if not name:
            show_message(self, "Aviso", "O nome completo não pode estar em branco.", kind="warning")
            self.entry_name.focus_set()
            return

        is_admin = (role == "admin")
        cpf_required = is_admin and (self.user is None or not self.user.has_cpf)

        if not self.user:
            if not username:
                show_message(self, "Aviso", "O nome de usuário (login) não pode estar em branco.", kind="warning")
                self.entry_username.focus_set()
                return

            if cpf_required:
                if not cpf:
                    self._cpf_mask.set_error_state(True)
                    show_message(
                        self,
                        "Aviso",
                        "O CPF é obrigatório para usuários com perfil de Administrador.",
                        kind="warning",
                    )
                    self.entry_cpf.focus_set()
                    return
                ok_cpf, _digits, msg_cpf = validate_cpf(cpf)
                if not ok_cpf:
                    self._cpf_mask.set_error_state(True)
                    show_message(self, "Aviso", msg_cpf, kind="warning")
                    self.entry_cpf.focus_set()
                    return
            elif cpf:
                ok_cpf, _digits, msg_cpf = validate_cpf(cpf)
                if not ok_cpf:
                    self._cpf_mask.set_error_state(True)
                    show_message(self, "Aviso", msg_cpf, kind="warning")
                    self.entry_cpf.focus_set()
                    return

            password = self.entry_password.get()
            if len(password) < 4:
                show_message(self, "Aviso", "A senha deve conter no mínimo 4 caracteres.", kind="warning")
                self.entry_password.focus_set()
                return

            self.result = {
                "name": name,
                "username": username,
                "cpf": cpf,
                "password": password,
                "role": role,
                "can_view_all": can_view_all,
                "is_active": is_active,
            }
        else:
            if cpf_required and not cpf:
                self._cpf_mask.set_error_state(True)
                show_message(
                    self,
                    "Aviso",
                    "O CPF é obrigatório para usuários com perfil de Administrador.",
                    kind="warning",
                )
                self.entry_cpf.focus_set()
                return
            if cpf:
                ok_cpf, _digits, msg_cpf = validate_cpf(cpf)
                if not ok_cpf:
                    self._cpf_mask.set_error_state(True)
                    show_message(self, "Aviso", msg_cpf, kind="warning")
                    self.entry_cpf.focus_set()
                    return
            self.result = {
                "name": name,
                "cpf": cpf,
                "role": role,
                "can_view_all": can_view_all,
                "is_active": is_active,
            }
        self.destroy()


class ResetPasswordDialog(ctk.CTkToplevel):
    """Modal para redefinir senha de usuário."""
    def __init__(self, parent, target_user: User):
        super().__init__(parent)
        self.title("Redefinir Senha")
        self.geometry("380x240")
        self.resizable(False, False)
        self.transient(parent)
        self.grab_set()

        self.new_password = None
        center_modal_on_parent(self, parent, 380, 240)

        self.container = ctk.CTkFrame(
            self,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.container.pack(fill="both", expand=True, padx=15, pady=15)

        self.lbl_title = ctk.CTkLabel(
            self.container,
            text=f"Redefinir Senha de {target_user.username}",
            font=ctk.CTkFont(size=14, weight="bold"),
            text_color=config.COLORS["text_dark"],
        )
        self.lbl_title.pack(pady=(12, 10))

        self.entry_pass = ctk.CTkEntry(
            self.container,
            height=36,
            placeholder_text="Nova Senha (mínimo 4 caracteres)",
            show="•",
            corner_radius=6,
        )
        self.entry_pass.pack(fill="x", padx=20, pady=(0, 15))
        self.entry_pass.bind("<Return>", lambda e: self._on_save())

        self.btn_save = ctk.CTkButton(
            self.container,
            text="Redefinir Senha",
            height=36,
            corner_radius=8,
            fg_color=config.COLORS["warning"],
            hover_color=config.COLORS["warning_hover"],
            text_color="#FFFFFF",
            command=self._on_save,
        )
        self.btn_save.pack(fill="x", padx=20, pady=(0, 8))

        self.wait_window(self)

    def _on_save(self):
        pwd = self.entry_pass.get()
        if len(pwd) < 4:
            show_message(self, "Aviso", "A nova senha deve ter no mínimo 4 caracteres.", kind="warning")
            return
        self.new_password = pwd
        self.destroy()


class UsersView(ctk.CTkFrame):
    """
    Tela de gerenciamento de usuários para administradores.
    - Listagem de usuários
    - Cadastro de novos usuários
    - Edição de permissões (perfil admin e permissão de consultar outros diários)
    - Redefinição de senha
    - Exclusão com proteção
    """

    def __init__(self, master, current_user: User, auth_service: AuthenticationService):
        super().__init__(master, fg_color="transparent")
        self.current_user = current_user
        self.auth_service = auth_service
        self._last_data_fingerprint = None

        self._build_ui()
        self._load_users()

    def on_view_activated(self, **_kwargs):
        """Recarrega a listagem apenas se a tabela de usuários foi alterada."""
        fp = get_data_fingerprint(self.auth_service.db_path, self.current_user.id, ("users",))
        if fp != self._last_data_fingerprint:
            self._load_users()

    def _build_ui(self):
        # Cabeçalho da tela
        self.header_card = ctk.CTkFrame(
            self,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.header_card.pack(fill="x", padx=20, pady=(15, 10))

        self.lbl_title = ctk.CTkLabel(
            self.header_card,
            text="👥 Gerenciamento de Usuários e Permissões",
            font=ctk.CTkFont(size=18, weight="bold"),
            text_color=config.COLORS["text_dark"],
        )
        self.lbl_title.pack(side="left", padx=15, pady=12)

        self.btn_new_user = ctk.CTkButton(
            self.header_card,
            text="➕ Cadastrar Novo Usuário",
            height=36,
            corner_radius=8,
            font=ctk.CTkFont(size=13, weight="bold"),
            fg_color=config.COLORS["primary"],
            hover_color=config.COLORS["primary_hover"],
            text_color="#FFFFFF",
            command=self._handle_create_user,
        )
        self.btn_new_user.pack(side="right", padx=15, pady=12)

        # Tabela / Lista de Usuários
        self.users_scroll = ctk.CTkScrollableFrame(
            self,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.users_scroll.pack(fill="both", expand=True, padx=20, pady=(0, 15))

    def _load_users(self):
        for widget in self.users_scroll.winfo_children():
            widget.destroy()

        users = self.auth_service.list_users(self.current_user)
        self._last_data_fingerprint = get_data_fingerprint(
            self.auth_service.db_path, self.current_user.id, ("users",)
        )

        for u in users:
            card = ctk.CTkFrame(
                self.users_scroll,
                corner_radius=10,
                fg_color=config.COLORS["card_dark_alt"],
                border_width=1,
                border_color=config.COLORS["border_dark"],
            )
            card.pack(fill="x", padx=10, pady=5)

            # Informações do Usuário
            info_frame = ctk.CTkFrame(card, fg_color="transparent")
            info_frame.pack(side="left", fill="both", expand=True, padx=15, pady=10)

            lbl_name = ctk.CTkLabel(
                info_frame,
                text=f"{u.full_name} (@{u.username})",
                font=ctk.CTkFont(size=15, weight="bold"),
                text_color=config.COLORS["text_dark"],
                anchor="w",
            )
            lbl_name.pack(fill="x")

            role_badge = "🛡️ Administrador" if u.is_admin else "👤 Usuário Padrão"
            view_perm = "• Pode consultar outros diários" if u.can_view_all_diaries else "• Acesso restrito às suas anotações"
            status_text = "🟢 Ativo" if u.is_active else "🔴 Desativado"
            if u.has_cpf:
                cpf_badge = f"🪪 CPF: {u.masked_cpf}"
            elif u.is_admin:
                cpf_badge = "⚠️ CPF obrigatório pendente"
            else:
                cpf_badge = "🪪 CPF: Não informado (opcional)"

            lbl_sub = ctk.CTkLabel(
                info_frame,
                text=f"Perfil: {role_badge}  |  {cpf_badge}  |  Permissão: {view_perm}  |  Status: {status_text}",
                font=ctk.CTkFont(size=12),
                text_color=config.COLORS["text_muted"],
                anchor="w",
            )
            lbl_sub.pack(fill="x", pady=(2, 0))

            # Ações à direita
            actions_frame = ctk.CTkFrame(card, fg_color="transparent")
            actions_frame.pack(side="right", padx=15, pady=10)

            btn_edit = ctk.CTkButton(
                actions_frame,
                text="✏️ Permissões",
                width=100,
                height=30,
                corner_radius=6,
                fg_color=config.COLORS["secondary"],
                hover_color=config.COLORS["secondary_hover"],
                text_color="#FFFFFF",
                command=lambda target=u: self._handle_edit_permissions(target),
            )
            btn_edit.pack(side="left", padx=4)

            btn_reset = ctk.CTkButton(
                actions_frame,
                text="🔑 Senha",
                width=80,
                height=30,
                corner_radius=6,
                fg_color=config.COLORS["card_dark_alt"],
                hover_color=config.COLORS["warning"],
                text_color=config.COLORS["button_text"],
                command=lambda target=u: self._handle_reset_password(target),
            )
            btn_reset.pack(side="left", padx=4)

            if u.id != self.current_user.id:
                btn_delete = ctk.CTkButton(
                    actions_frame,
                    text="🗑️",
                    width=36,
                    height=30,
                    corner_radius=6,
                    fg_color=config.COLORS["card_dark_alt"],
                    hover_color=config.COLORS["danger"],
                    text_color=config.COLORS["button_text"],
                    command=lambda target=u: self._handle_delete_user(target),
                )
                btn_delete.pack(side="left", padx=4)

    def _handle_create_user(self):
        diag = UserModalDialog(self, "Cadastrar Novo Usuário")
        if diag.result:
            res = diag.result
            new_u, msg = self.auth_service.create_user(
                creator=self.current_user,
                username=res["username"],
                full_name=res["name"],
                password=res["password"],
                role=res["role"],
                can_view_all_diaries=res["can_view_all"],
                is_active=res.get("is_active", True),
                cpf=res.get("cpf", ""),
                require_cpf=(res["role"] == "admin"),
            )
            if new_u:
                show_message(self, "Sucesso", msg, kind="success")
                self._load_users()
            else:
                show_message(self, "Erro", msg, kind="danger")

    def _handle_edit_permissions(self, target_user: User):
        diag = UserModalDialog(self, f"Editar {target_user.username}", user=target_user)
        if diag.result:
            res = diag.result
            new_cpf = (res.get("cpf") or "").strip()
            updated_u = None
            if new_cpf:
                updated_u, cpf_msg = self.auth_service.set_user_cpf(
                    user_id=target_user.id,
                    cpf=new_cpf,
                    requester=self.current_user,
                )
                if not updated_u:
                    show_message(self, "Aviso", f"Não foi possível vincular o CPF:\n{cpf_msg}", kind="warning")
                    return

            ok, msg = self.auth_service.update_user_permissions(
                requester=self.current_user,
                target_user_id=target_user.id,
                role=res["role"],
                can_view_all_diaries=res["can_view_all"],
                is_active=res["is_active"],
                require_cpf_for_admin=True,
            )
            if not ok:
                show_message(self, "Erro", msg, kind="danger")
                self._load_users()
                return

            if updated_u and updated_u.id == self.current_user.id:
                self.current_user = updated_u
                top = self.winfo_toplevel()
                if hasattr(top, "current_user") and top.current_user and top.current_user.id == updated_u.id:
                    top.current_user = updated_u
                    if hasattr(top, "_refresh_user_cpf_ui"):
                        top._refresh_user_cpf_ui()

            show_message(self, "Atualizado", msg, kind="success")
            self._load_users()

    def _handle_reset_password(self, target_user: User):
        diag = ResetPasswordDialog(self, target_user)
        if diag.new_password:
            ok, msg = self.auth_service.admin_reset_password(
                self.current_user, target_user.id, diag.new_password
            )
            if ok:
                show_message(self, "Senha Redefinida", msg, kind="success")
            else:
                show_message(self, "Erro", msg, kind="danger")

    def _handle_delete_user(self, target_user: User):
        confirmed = ask_confirmation(
            self,
            "Confirmação de Exclusão",
            f"Deseja realmente excluir o usuário '{target_user.full_name}' (@{target_user.username})?\n\n"
            "⚠️ Todas as anotações deste usuário serão excluídas definitivamente.",
            kind="danger",
        )
        if confirmed:
            ok, msg = self.auth_service.delete_user(self.current_user, target_user.id)
            if ok:
                show_message(self, "Excluído", msg, kind="success")
                self._load_users()
            else:
                show_message(self, "Erro", msg, kind="danger")
