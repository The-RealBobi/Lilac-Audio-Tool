namespace Level5.AudioTool.Core.Cri;

public sealed class HcaKeyUnavailableException()
    : IOException("The HCA decryption key was not found. Place the game's .hcakey file beside the AWB.");
