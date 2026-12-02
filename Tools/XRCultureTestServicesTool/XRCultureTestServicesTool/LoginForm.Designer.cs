namespace XRCultureTestServicesTool
{
    partial class LoginForm
    {
        /// <summary>
        /// Required designer variable.
        /// </summary>
        private System.ComponentModel.IContainer components = null;

        /// <summary>
        /// Clean up any resources being used.
        /// </summary>
        /// <param name="disposing">true if managed resources should be disposed; otherwise, false.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing && (components != null))
            {
                components.Dispose();
            }
            base.Dispose(disposing);
        }

        #region Windows Form Designer generated code

        /// <summary>
        /// Required method for Designer support - do not modify
        /// the contents of this method with the code editor.
        /// </summary>
        private void InitializeComponent()
        {
            label1 = new Label();
            _textBoxUser = new TextBox();
            _textBoxPassword = new TextBox();
            label2 = new Label();
            _buttonCancel = new Button();
            _buttonOK = new Button();
            SuspendLayout();
            // 
            // label1
            // 
            label1.AutoSize = true;
            label1.Location = new Point(9, 15);
            label1.Name = "label1";
            label1.Size = new Size(30, 15);
            label1.TabIndex = 0;
            label1.Text = "User";
            // 
            // _textBoxUser
            // 
            _textBoxUser.Location = new Point(70, 11);
            _textBoxUser.Name = "_textBoxUser";
            _textBoxUser.Size = new Size(133, 23);
            _textBoxUser.TabIndex = 1;
            // 
            // _textBoxPassword
            // 
            _textBoxPassword.Location = new Point(70, 40);
            _textBoxPassword.Name = "_textBoxPassword";
            _textBoxPassword.Size = new Size(133, 23);
            _textBoxPassword.TabIndex = 3;
            // 
            // label2
            // 
            label2.AutoSize = true;
            label2.Location = new Point(9, 44);
            label2.Name = "label2";
            label2.Size = new Size(57, 15);
            label2.TabIndex = 2;
            label2.Text = "Password";
            // 
            // _buttonCancel
            // 
            _buttonCancel.DialogResult = DialogResult.Cancel;
            _buttonCancel.Location = new Point(9, 84);
            _buttonCancel.Name = "_buttonCancel";
            _buttonCancel.Size = new Size(75, 23);
            _buttonCancel.TabIndex = 4;
            _buttonCancel.Text = "Cancel";
            _buttonCancel.UseVisualStyleBackColor = true;
            // 
            // _buttonOK
            // 
            _buttonOK.DialogResult = DialogResult.OK;
            _buttonOK.Location = new Point(128, 84);
            _buttonOK.Name = "_buttonOK";
            _buttonOK.Size = new Size(75, 23);
            _buttonOK.TabIndex = 5;
            _buttonOK.Text = "OK";
            _buttonOK.UseVisualStyleBackColor = true;
            // 
            // LoginForm
            // 
            AcceptButton = _buttonOK;
            AutoScaleDimensions = new SizeF(7F, 15F);
            AutoScaleMode = AutoScaleMode.Font;
            CancelButton = _buttonCancel;
            ClientSize = new Size(214, 116);
            Controls.Add(_buttonOK);
            Controls.Add(_buttonCancel);
            Controls.Add(_textBoxPassword);
            Controls.Add(label2);
            Controls.Add(_textBoxUser);
            Controls.Add(label1);
            MaximizeBox = false;
            MinimizeBox = false;
            Name = "LoginForm";
            StartPosition = FormStartPosition.CenterScreen;
            Text = "Login";
            ResumeLayout(false);
            PerformLayout();
        }

        #endregion

        private Label label1;
        private TextBox _textBoxUser;
        private TextBox _textBoxPassword;
        private Label label2;
        private Button _buttonCancel;
        private Button _buttonOK;
    }
}