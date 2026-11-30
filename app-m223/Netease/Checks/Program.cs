using HuayuanMusic.Provider.Netease;

var payload = new { s = "海阔天空", type = 1, offset = 0, limit = 30 };
const string expectedJson = """{"s":"海阔天空","type":1,"offset":0,"limit":30}""";
const string expectedParams = "TWbq2od3r15dhdJWkml3xpuPRzq5IPv95LnNYrai3PEyDuqJk5ZQgOpfMV35JAyNXiBs4QNkxDXwdMoM36eOsch4F2WIHVRY82eh4c4AxwIH3nH/Ke0KrlrlLjXuOaia";
const string expectedKey = "d473b9eca232f1b4090dd606b0df86de318748dd2eec307e4ed4345030fc4ee30331e598f41d5a6f5befaab94630ea1a1eda7cfade84fbec1a907913d2e4d2c8744bc572b99a050075e075b4537f645ecfa994f95906c32818e076aeda6bdb906bfa0bb96c4cf4bc3ed6d9ab76cf08441153d9d85e1ea3d78fa8d9210d581cee";

var actual = NeteaseProtocol.Weapi(payload, "aaaaaaaaaaaaaaaa");
if (NeteaseProtocol.Serialize(payload) != expectedJson)
    throw new InvalidDataException("R32-b v2 JSON vector mismatch.");
if (actual.Params != expectedParams)
    throw new InvalidDataException("R32-b v2 AES vector mismatch.");
if (actual.EncSecKey != expectedKey)
    throw new InvalidDataException("R32-b v2 RSA vector mismatch.");
Console.WriteLine("R32-b v2 JSON, AES and RSA vectors passed.");
