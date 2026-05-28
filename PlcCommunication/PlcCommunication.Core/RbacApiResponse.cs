namespace PlcCommunication.Core;

public class RbacApiResponse
{
    public int StatusCode { get; set; } = 200;

    public object? Body { get; set; }

    public static RbacApiResponse Ok(object? body = null)
    {
        return new RbacApiResponse
        {
            StatusCode = 200,
            Body = body
        };
    }

    public static RbacApiResponse Created(object? body = null)
    {
        return new RbacApiResponse
        {
            StatusCode = 201,
            Body = body
        };
    }

    public static RbacApiResponse BadRequest(string message)
    {
        return new RbacApiResponse
        {
            StatusCode = 400,
            Body = new
            {
                success = false,
                message = message
            }
        };
    }

    public static RbacApiResponse Forbidden(string message)
    {
        return new RbacApiResponse
        {
            StatusCode = 403,
            Body = new
            {
                success = false,
                message = message
            }
        };
    }

    public static RbacApiResponse NotFound(string message)
    {
        return new RbacApiResponse
        {
            StatusCode = 404,
            Body = new
            {
                success = false,
                message = message
            }
        };
    }

    public static RbacApiResponse Error(string message)
    {
        return new RbacApiResponse
        {
            StatusCode = 500,
            Body = new
            {
                success = false,
                message = message
            }
        };
    }
}
