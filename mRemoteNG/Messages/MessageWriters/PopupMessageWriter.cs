using System;
using System.Windows.Forms;
using System.Threading;
using mRemoteNG.UI.Forms;
using mRemoteNG.Resources.Language;

namespace mRemoteNG.Messages.MessageWriters
{
    public class PopupMessageWriter : IMessageWriter
    {
        public void Write(IMessage message)
        {
            if (FrmMain.IsCreated && FrmMain.Default.InvokeRequired)
            {
                // A modal notification must not block a background save
                // while the UI waits for a bounded close result.
                Thread popup = new(() => ShowMessage(message)) { IsBackground = true };
                popup.SetApartmentState(ApartmentState.STA);
                popup.Start();
                return;
            }

            ShowMessage(message);
        }

        private static void ShowMessage(IMessage message)
        {
            switch (message.Class)
            {
                case MessageClass.DebugMsg:
                    MessageBox.Show(message.Text, string.Format(Language.TitleInformation, message.Date),
                                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                    break;
                case MessageClass.InformationMsg:
                    MessageBox.Show(message.Text, string.Format(Language.TitleInformation, message.Date),
                                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                    break;
                case MessageClass.WarningMsg:
                    MessageBox.Show(message.Text, string.Format(Language.TitleWarning, message.Date),
                                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    break;
                case MessageClass.ErrorMsg:
                    MessageBox.Show(message.Text, string.Format(Language.TitleError, message.Date),
                                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                    break;
                default:
                    throw new ArgumentOutOfRangeException();
            }
        }
    }
}
